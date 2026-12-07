// Petit serveur OPC UA de démonstration pour tester l'API sans automate réel.
// Espace de noms : urn:opcua-gateway:demo  -> variables Demo.Temperature, Demo.Setpoint, Demo.Counter,
// Demo.Message, Demo.Values (tableau) et méthode Demo.Add(a, b).
using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

var port = args.Length > 0 ? int.Parse(args[0]) : 4840;
var telemetry = DefaultTelemetry.Create(b => { });

var config = new ApplicationConfiguration(telemetry)
{
    ApplicationName = "OpcUaDemoServer",
    ApplicationUri = $"urn:{System.Net.Dns.GetHostName()}:OpcUaDemoServer",
    ApplicationType = ApplicationType.Server,
    SecurityConfiguration = new SecurityConfiguration
    {
        ApplicationCertificate = new CertificateIdentifier
        {
            StoreType = CertificateStoreType.Directory,
            StorePath = "pki-server/own",
            SubjectName = "CN=OpcUaDemoServer, O=OpcUaGateway",
        },
        TrustedPeerCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = "pki-server/trusted" },
        TrustedIssuerCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = "pki-server/issuer" },
        RejectedCertificateStore = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = "pki-server/rejected" },
        AutoAcceptUntrustedCertificates = true, // démo uniquement
    },
    TransportQuotas = new TransportQuotas(),
    ServerConfiguration = new ServerConfiguration
    {
        BaseAddresses = { $"opc.tcp://localhost:{port}" },
        SecurityPolicies =
        {
            new ServerSecurityPolicy { SecurityMode = MessageSecurityMode.None, SecurityPolicyUri = SecurityPolicies.None },
            new ServerSecurityPolicy { SecurityMode = MessageSecurityMode.SignAndEncrypt, SecurityPolicyUri = SecurityPolicies.Basic256Sha256 },
        },
        UserTokenPolicies = { new UserTokenPolicy(UserTokenType.Anonymous) },
    },
};
await config.ValidateAsync(ApplicationType.Server);

var application = new ApplicationInstance(config, telemetry);
await application.CheckApplicationInstanceCertificatesAsync(false, null);

var server = new StandardServer();
server.AddNodeManager(new DemoNodeManagerFactory());
await application.StartAsync(server);
Console.WriteLine($"Serveur OPC UA de démo démarré sur opc.tcp://localhost:{port} (Ctrl+C pour arrêter).");

var stop = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult();
await stop.Task;
await server.StopAsync();

sealed class DemoNodeManagerFactory : INodeManagerFactory
{
    public StringCollection NamespacesUris => [DemoNodeManager.NamespaceUri];

    public INodeManager Create(IServerInternal server, ApplicationConfiguration configuration) => new DemoNodeManager(server, configuration);
}

sealed class DemoNodeManager : CustomNodeManager2
{
    public const string NamespaceUri = "urn:opcua-gateway:demo";
    private Timer? _timer;

    public DemoNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        : base(server, configuration, NamespaceUri)
    {
    }

    public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        lock (Lock)
        {
            var ns = NamespaceIndex;
            var folder = new FolderState(null)
            {
                NodeId = new NodeId("Demo", ns),
                BrowseName = new QualifiedName("Demo", ns),
                DisplayName = "Demo",
                TypeDefinitionId = ObjectTypeIds.FolderType,
                EventNotifier = EventNotifiers.None,
            };
            folder.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
            if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out var refs))
            {
                externalReferences[ObjectIds.ObjectsFolder] = refs = new List<IReference>();
            }
            refs.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, folder.NodeId));

            var temperature = AddVariable(folder, "Temperature", DataTypeIds.Double, 21.5, writable: false);
            AddVariable(folder, "Setpoint", DataTypeIds.Float, 20.0f, writable: true);
            var counter = AddVariable(folder, "Counter", DataTypeIds.Int32, 0, writable: true);
            AddVariable(folder, "Message", DataTypeIds.String, "Bonjour", writable: true);
            AddVariable(folder, "Values", DataTypeIds.Int16, new short[] { 1, 2, 3 }, writable: true, ValueRanks.OneDimension);

            var add = new MethodState(folder)
            {
                NodeId = new NodeId("Demo.Add", ns),
                BrowseName = new QualifiedName("Add", ns),
                DisplayName = "Add",
                ReferenceTypeId = ReferenceTypeIds.HasComponent,
                Executable = true,
                UserExecutable = true,
            };
            add.InputArguments = new PropertyState<Argument[]>(add)
            {
                NodeId = new NodeId("Demo.Add.InputArguments", ns),
                BrowseName = BrowseNames.InputArguments,
                DisplayName = BrowseNames.InputArguments,
                TypeDefinitionId = VariableTypeIds.PropertyType,
                ReferenceTypeId = ReferenceTypeIds.HasProperty,
                DataType = DataTypeIds.Argument,
                ValueRank = ValueRanks.OneDimension,
                Value =
                [
                    new Argument { Name = "a", DataType = DataTypeIds.Int32, ValueRank = ValueRanks.Scalar },
                    new Argument { Name = "b", DataType = DataTypeIds.Int32, ValueRank = ValueRanks.Scalar },
                ],
            };
            add.OutputArguments = new PropertyState<Argument[]>(add)
            {
                NodeId = new NodeId("Demo.Add.OutputArguments", ns),
                BrowseName = BrowseNames.OutputArguments,
                DisplayName = BrowseNames.OutputArguments,
                TypeDefinitionId = VariableTypeIds.PropertyType,
                ReferenceTypeId = ReferenceTypeIds.HasProperty,
                DataType = DataTypeIds.Argument,
                ValueRank = ValueRanks.OneDimension,
                Value = [new Argument { Name = "sum", DataType = DataTypeIds.Int32, ValueRank = ValueRanks.Scalar }],
            };
            add.OnCallMethod2 = (_, _, _, inputs, outputs) =>
            {
                outputs[0] = (int)inputs[0] + (int)inputs[1];
                return ServiceResult.Good;
            };
            folder.AddChild(add);

            AddPredefinedNode(SystemContext, folder);

            // Structure de type Kepware : Canal > Équipement > Tags, plus des nœuds que l'exploration doit ignorer.
            var channel = AddFolder("Channel1", "Channel1", externalReferences);
            var device = AddChildFolder(channel, "Channel1.Device1", "Device1");
            AddVariable(device, "Channel1.Device1.Tag1", "Tag1", DataTypeIds.UInt16, (ushort)12, writable: true);
            AddVariable(device, "Channel1.Device1.Tag2", "Tag2", DataTypeIds.Boolean, true, writable: true);
            AddVariable(device, "Channel1.Device1.ReadOnlyForUser", "ReadOnlyForUser", DataTypeIds.Float, 1.5f, writable: true, userWritable: false);
            AddVariable(device, "Channel1.Device1.Date", "Date", DataTypeIds.DateTime, DateTime.UtcNow, writable: false);
            var system = AddChildFolder(channel, "Channel1._System", "_System");
            AddVariable(system, "Channel1._System._Enabled", "_Enabled", DataTypeIds.Boolean, true, writable: false);
            var modbus = AddFolder("Generic_Modbus", "Generic_Modbus", externalReferences);
            AddVariable(modbus, "Generic_Modbus.Tag", "Tag", DataTypeIds.Int32, 0, writable: false);
            AddPredefinedNode(SystemContext, channel);
            AddPredefinedNode(SystemContext, modbus);

            // Simulation : la température varie et le compteur s'incrémente chaque seconde.
            var random = new Random();
            _timer = new Timer(_ =>
            {
                lock (Lock)
                {
                    temperature.Value = Math.Round(20 + random.NextDouble() * 5, 2);
                    temperature.Timestamp = DateTime.UtcNow;
                    temperature.ClearChangeMasks(SystemContext, false);
                    counter.Value = (int)counter.Value + 1;
                    counter.Timestamp = DateTime.UtcNow;
                    counter.ClearChangeMasks(SystemContext, false);
                }
            }, null, 1000, 1000);
        }
    }

    private FolderState AddFolder(string id, string name, IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        var folder = new FolderState(null)
        {
            NodeId = new NodeId(id, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = name,
            TypeDefinitionId = ObjectTypeIds.FolderType,
        };
        folder.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
        externalReferences[ObjectIds.ObjectsFolder].Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, folder.NodeId));
        return folder;
    }

    private FolderState AddChildFolder(FolderState parent, string id, string name)
    {
        var folder = new FolderState(parent)
        {
            NodeId = new NodeId(id, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = name,
            TypeDefinitionId = ObjectTypeIds.FolderType,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
        };
        parent.AddChild(folder);
        return folder;
    }

    private BaseDataVariableState AddVariable(FolderState parent, string id, string name, NodeId dataType, object value, bool writable, bool userWritable = true)
    {
        var variable = AddVariable(parent, name, dataType, value, writable, nodeId: id);
        if (!userWritable)
        {
            variable.UserAccessLevel = AccessLevels.CurrentRead;
        }
        return variable;
    }

    private BaseDataVariableState AddVariable(FolderState parent, string name, NodeId dataType, object value, bool writable, int valueRank = ValueRanks.Scalar, string? nodeId = null)
    {
        var variable = new BaseDataVariableState(parent)
        {
            NodeId = new NodeId(nodeId ?? $"Demo.{name}", NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = name,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            DataType = dataType,
            ValueRank = valueRank,
            AccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
            UserAccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
            Value = value,
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow,
        };
        parent.AddChild(variable);
        return variable;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer?.Dispose();
        }
        base.Dispose(disposing);
    }
}
