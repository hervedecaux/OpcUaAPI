using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;
using OpcUaGateway.Api.Acquisition;
using OpcUaGateway.Api.Options;

namespace OpcUaGateway.Api.Opc;

/// <summary>
/// Gère une session OPC UA partagée : création de la configuration client, du certificat,
/// connexion au démarrage, reconnexion automatique et fermeture propre.
/// </summary>
public sealed class OpcUaSessionManager : IHostedService, IAsyncDisposable
{
    private readonly OpcUaOptions _options;
    private readonly ILogger<OpcUaSessionManager> _logger;
    private readonly ITelemetryContext _telemetry;
    private readonly OutageJournal _journal;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly object _reconnectLock = new();

    private ApplicationConfiguration? _configuration;
    private SessionReconnectHandler? _reconnectHandler;
    private ISession? _session;

    public OpcUaSessionManager(IOptions<OpcUaOptions> options, ILogger<OpcUaSessionManager> logger, OpcUaTelemetry telemetry, OutageJournal journal)
    {
        _journal = journal;
        _options = options.Value;
        _logger = logger;
        _telemetry = telemetry;
    }

    public ITelemetryContext Telemetry => _telemetry;

    public OpcUaOptions Options => _options;

    public bool IsConnected => _session is { Connected: true } && !IsReconnecting;

    public bool IsReconnecting => _reconnectHandler?.State is SessionReconnectHandler.ReconnectState.Triggered or SessionReconnectHandler.ReconnectState.Reconnecting;

    public ISession? CurrentSession => _session;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _configuration = await CreateConfigurationAsync(cancellationToken).ConfigureAwait(false);
        _reconnectHandler = new SessionReconnectHandler(_telemetry, true, _options.ReconnectPeriodMs * 6);

        // Le démarrage de l'API ne doit pas échouer si le serveur OPC UA est indisponible :
        // la connexion sera retentée à la première requête.
        try
        {
            await GetSessionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Connexion initiale à {Endpoint} impossible, nouvelle tentative à la prochaine requête.", _options.EndpointUrl);
        }
    }

    /// <summary>
    /// Retourne la session active, en la créant si nécessaire.
    /// </summary>
    public async Task<ISession> GetSessionAsync(CancellationToken cancellationToken = default)
    {
        if (IsReconnecting)
        {
            throw new OpcUaUnavailableException("Reconnexion au serveur OPC UA en cours.");
        }

        var session = _session;
        if (session is { Connected: true })
        {
            return session;
        }

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session is { Connected: true })
            {
                return _session;
            }

            if (_session is not null)
            {
                await CloseSessionAsync(_session).ConfigureAwait(false);
                _session = null;
            }

            _session = await CreateSessionAsync(cancellationToken).ConfigureAwait(false);
            _journal.ReportUp(OutageSource.OpcUa, "Session OPC UA ouverte");
            return _session;
        }
        catch (OpcUaUnavailableException ex)
        {
            _journal.ReportDown(OutageSource.OpcUa, ex.Message);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _journal.ReportDown(OutageSource.OpcUa, $"Connexion impossible à {_options.EndpointUrl} : {ex.Message}");
            throw new OpcUaUnavailableException($"Impossible de se connecter à {_options.EndpointUrl} : {ex.Message}", ex);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task<ISession> CreateSessionAsync(CancellationToken cancellationToken)
    {
        var configuration = _configuration ?? throw new InvalidOperationException("Configuration OPC UA non initialisée.");

        _logger.LogInformation("Connexion à {Endpoint} (sécurité : {Security}, certificats : {Pki})...", _options.EndpointUrl, _options.UseSecurity, _configuration?.SecurityConfiguration.ApplicationCertificate.StorePath);

        var endpointDescription = await CoreClientUtils.SelectEndpointAsync(
            configuration, _options.EndpointUrl, _options.UseSecurity, _telemetry, cancellationToken).ConfigureAwait(false)
            ?? throw new OpcUaUnavailableException($"Aucun endpoint compatible trouvé sur {_options.EndpointUrl}.");

        var endpointConfiguration = EndpointConfiguration.Create(configuration);
        var endpoint = new ConfiguredEndpoint(null, endpointDescription, endpointConfiguration);

        IUserIdentity identity = string.IsNullOrWhiteSpace(_options.UserName)
            ? new UserIdentity()
            : new UserIdentity(_options.UserName, System.Text.Encoding.UTF8.GetBytes(_options.Password ?? string.Empty));

        var factory = new DefaultSessionFactory(_telemetry);
        var session = await factory.CreateAsync(
            configuration,
            endpoint,
            updateBeforeConnect: false,
            checkDomain: false,
            sessionName: $"{_options.ApplicationName}-{Environment.MachineName}",
            sessionTimeout: _options.SessionTimeoutMs,
            identity,
            preferredLocales: null,
            cancellationToken).ConfigureAwait(false);

        session.KeepAliveInterval = 5_000;
        session.KeepAlive += OnKeepAlive;

        _logger.LogInformation("Session OPC UA ouverte sur {Endpoint} ({Mode} / {Policy}).",
            endpointDescription.EndpointUrl,
            endpointDescription.SecurityMode,
            SecurityPolicies.GetDisplayName(endpointDescription.SecurityPolicyUri));

        return session;
    }

    private void OnKeepAlive(ISession session, KeepAliveEventArgs e)
    {
        if (!ServiceResult.IsBad(e.Status))
        {
            return;
        }

        lock (_reconnectLock)
        {
            if (!ReferenceEquals(session, _session) || _reconnectHandler is null)
            {
                return;
            }

            _logger.LogWarning("Perte de communication avec le serveur OPC UA ({Status}), reconnexion...", e.Status);
            _journal.ReportDown(OutageSource.OpcUa, $"Keep-alive en échec : {e.Status}");
            var state = _reconnectHandler.BeginReconnect(session, _options.ReconnectPeriodMs, OnReconnectComplete);
            if (state == SessionReconnectHandler.ReconnectState.Triggered)
            {
                e.CancelKeepAlive = true;
            }
        }
    }

    private void OnReconnectComplete(object? sender, EventArgs e)
    {
        lock (_reconnectLock)
        {
            if (_reconnectHandler?.Session is { } newSession && !ReferenceEquals(newSession, _session))
            {
                // Le SDK a recréé une nouvelle session (les abonnements y sont transférés).
                var old = _session;
                _session = newSession;
                if (old is not null)
                {
                    old.KeepAlive -= OnKeepAlive;
                    old.Dispose();
                }
                newSession.KeepAlive += OnKeepAlive;
            }

            if (_session is { Connected: true })
            {
                _journal.ReportUp(OutageSource.OpcUa, "Reconnexion automatique");
                _logger.LogInformation("Reconnexion OPC UA terminée.");
            }
            else
            {
                _logger.LogWarning("Reconnexion OPC UA abandonnée, nouvelle session à la prochaine demande.");
            }
        }
    }

    private async Task<ApplicationConfiguration> CreateConfigurationAsync(CancellationToken cancellationToken)
    {
        // Chemin relatif résolu par rapport au dossier de l'application (sous IIS, le dossier courant est inetsrv).
        var pki = Path.IsPathRooted(_options.PkiRoot)
            ? _options.PkiRoot
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, _options.PkiRoot));
        var configuration = new ApplicationConfiguration(_telemetry)
        {
            ApplicationName = _options.ApplicationName,
            ApplicationUri = Utils.Format("urn:{0}:{1}", System.Net.Dns.GetHostName(), _options.ApplicationName),
            ApplicationType = ApplicationType.Client,
            ProductUri = $"urn:{_options.ApplicationName}",
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "own"),
                    SubjectName = $"CN={_options.ApplicationName}, O=OpcUaGateway, DC={System.Net.Dns.GetHostName()}",
                },
                TrustedPeerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "trusted"),
                },
                TrustedIssuerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "issuer"),
                },
                RejectedCertificateStore = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "rejected"),
                },
                AutoAcceptUntrustedCertificates = _options.AutoAcceptUntrustedCertificates,
                AddAppCertToTrustedStore = false,
                RejectSHA1SignedCertificates = _options.RejectSha1SignedCertificates,
                MinimumCertificateKeySize = _options.MinimumCertificateKeySize,
            },
            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = _options.OperationTimeoutMs },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = (int)_options.SessionTimeoutMs },
        };

        await configuration.ValidateAsync(ApplicationType.Client, cancellationToken).ConfigureAwait(false);

        configuration.CertificateValidator.CertificateValidation += (_, e) =>
        {
            if (e.Error.StatusCode == StatusCodes.BadCertificateUntrusted && _options.AutoAcceptUntrustedCertificates)
            {
                _logger.LogWarning("Certificat serveur non approuvé accepté automatiquement : {Subject}", e.Certificate.Subject);
                e.Accept = true;
            }
            else if (!e.Accept && e.Error.StatusCode == StatusCodes.BadCertificatePolicyCheckFailed)
            {
                _logger.LogError("Certificat serveur refusé ({Status}) : {Subject}. Il est probablement signé en SHA1 ou avec une clé trop courte : "
                    + "régénérez-le en SHA256 côté serveur, ou réglez OpcUa:RejectSha1SignedCertificates / OpcUa:MinimumCertificateKeySize.",
                    e.Error.StatusCode, e.Certificate.Subject);
            }
            else if (!e.Accept)
            {
                _logger.LogError("Certificat serveur refusé ({Status}) : {Subject}. Copiez-le de {Rejected} vers {Trusted} pour l'approuver.",
                    e.Error.StatusCode, e.Certificate.Subject, Path.Combine(pki, "rejected"), Path.Combine(pki, "trusted"));
            }
        };

        // Crée le certificat applicatif s'il n'existe pas encore.
        var application = new ApplicationInstance(configuration, _telemetry);
        var hasCertificate = await application.CheckApplicationInstanceCertificatesAsync(false, null, cancellationToken).ConfigureAwait(false);
        if (!hasCertificate)
        {
            throw new InvalidOperationException("Certificat applicatif OPC UA invalide.");
        }

        return configuration;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _reconnectHandler?.CancelReconnect();
        if (_session is not null)
        {
            await CloseSessionAsync(_session).ConfigureAwait(false);
            _session = null;
        }
    }

    private async Task CloseSessionAsync(ISession session)
    {
        try
        {
            session.KeepAlive -= OnKeepAlive;
            await session.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Erreur à la fermeture de la session OPC UA.");
        }
        finally
        {
            session.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _reconnectHandler?.Dispose();
        _connectLock.Dispose();
    }
}

/// <summary>Le serveur OPC UA n'est pas joignable (traduit en HTTP 503).</summary>
public sealed class OpcUaUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
