# OPC UA Gateway API

API REST ASP.NET Core (.NET 10) qui expose les services d'un serveur OPC UA :
lecture, écriture, navigation dans l'espace d'adressage, appel de méthodes et suivi temps réel.

Basée sur le SDK officiel de l'OPC Foundation (`OPCFoundation.NetStandard.Opc.Ua.Client` 1.5.378).

## Démarrage rapide

```bash
# 1. Serveur OPC UA de démonstration (opc.tcp://localhost:4840)
dotnet run --project tools/OpcUaDemoServer

# 2. API (http://localhost:5145, Swagger UI sur /swagger)
dotnet run --project src/OpcUaGateway.Api --launch-profile http

# 3. (facultatif) Application de test Blazor (http://localhost:5137)
dotnet run --project tools/OpcUaGateway.TestApp --launch-profile http
```

## Application de test (`tools/OpcUaGateway.TestApp`)

Petite application Blazor Server (.NET 10) qui exerce toutes les fonctions de l'API, une page par domaine :

| Page | Routes testées |
|------|----------------|
| Connexion & serveur | `GET /health`, `GET /api/server/status` ; choix de l'URL, de la clé et de son transport (en-tête `X-Api-Key`, `?apiKey=`, aucune clé pour vérifier le 401) |
| Lecture | `GET /api/nodes/value`, `GET /api/nodes/values`, `POST /api/nodes/read`, `GET /api/nodes/details` |
| Écriture | `POST /api/nodes/write` (valeurs saisies en JSON ; 403 attendu avec une clé lecture seule) |
| Navigation | `GET /api/nodes/browse` (avec fil d'Ariane), `browse/tree`, `browse/variables` (JSON et CSV) |
| Méthodes | `POST /api/nodes/call`, affichage des InputArguments / OutputArguments de la méthode |
| Temps réel SSE | `GET /api/subscriptions/stream`, au choix par le client .NET (HttpClient) ou par le navigateur (`EventSource` + `?apiKey=`) |
| Temps réel SignalR | hub `/hubs/opcua` : `Subscribe`, `SubscribeEquipment`, `Unsubscribe`, `UnsubscribeAll`, `GetSubscriptions`, `Read`, `Write`, messages `DataChange`, reconnexion automatique ; clé par en-tête, `?apiKey=` ou `accessTokenFactory` ; transport au choix ; `GET /api/subscriptions/hub` |
| Acquisition IRIS | `GET status`, `GET/PUT/DELETE nodes`, `PUT nodes/batch`, `GET samples` (JSON et CSV) |
| Historique (graphe) | `GET /api/acquisition/history` : graphe SVG en escalier, interruptions grisées, trous (`Gap`, `Bad`, `NoData`) marqués sous l'axe, mode changements ou pas fixe |
| Interruptions | `GET /api/acquisition/outages/active` (actualisation automatique) et `GET /api/acquisition/outages` (période, filtre par source, totaux) |

Chaque appel affiche la requête, le statut HTTP, la durée et la réponse JSON. Les paramètres (URL, clé) valent pour un onglet :
deux onglets permettent de comparer une clé lecture seule et une clé lecture/écriture, ou de vérifier qu'un nœud SignalR
est partagé entre deux clients (colonne *Clients* de l'état du hub).

Configuration (`tools/OpcUaGateway.TestApp/appsettings.json`, section `Gateway`) : `BaseUrl` de l'API, NodeId proposés par
défaut (serveur de démo `ns=2;s=Demo.*` ; à remplacer par des tags Kepware), et clés proposées dans la liste déroulante,
à placer dans les secrets utilisateur plutôt que dans le fichier versionné :

```bash
cd tools/OpcUaGateway.TestApp
dotnet user-secrets set "Gateway:ApiKeys:0:Name" "lecture/écriture"
dotnet user-secrets set "Gateway:ApiKeys:0:Key"  "<clé>"
dotnet user-secrets set "Gateway:ApiKeys:1:Name" "lecture seule"
dotnet user-secrets set "Gateway:ApiKeys:1:Key"  "<autre clé>"
```

Le mode SSE « navigateur » ouvre le flux depuis la page web : ajouter l'origine de l'application de test aux origines
autorisées de l'API (`Cors:AllowedOrigins`, ex. `http://localhost:5137`). Les autres pages appellent l'API depuis le serveur
Blazor et n'ont pas besoin de CORS.

### Développer contre le Kepware de production

Le profil de lancement `kepware-production` (`src/OpcUaGateway.Api/Properties/launchSettings.json`) garde
l'environnement Development (Swagger, certificats acceptés automatiquement) mais vise le Kepware de production :

1. Remplacer `SERVEUR-KEPWARE` par le nom ou l'IP du serveur dans `OpcUa__EndpointUrl`.
2. Choisir `kepware-production` dans la liste de démarrage de Visual Studio, ou `dotnet run --launch-profile kepware-production`.
3. Si Kepware exige un compte, le mettre en user-secrets (jamais dans le profil, qui est versionné) :
   `dotnet user-secrets set "OpcUa:UserName" "..."` et `dotnet user-secrets set "OpcUa:Password" "..."`.
4. Au premier lancement, approuver le certificat `OpcUaGateway` de votre poste dans Kepware
   (*OPC UA Configuration Manager* → *Trusted Clients* → *Trust*).

Attention : les écritures et appels de méthodes agissent alors sur les automates réels (préférer un compte Kepware
en lecture seule). L'acquisition continue d'écrire dans l'IRIS local de `appsettings.Development.json`.

Ensuite, ouvrir `http://localhost:5145/swagger` ou utiliser `src/OpcUaGateway.Api/OpcUaGateway.Api.http`.

En Development, l'API se connecte au serveur de démo (`opc.tcp://localhost:4840`).
Hors Development, elle vise Kepware (`opc.tcp://localhost:49320` par défaut) : adapter `OpcUa:EndpointUrl` dans `appsettings.json`.

## Configuration par environnement et déploiement

ASP.NET Core choisit ses fichiers de configuration selon la variable `ASPNETCORE_ENVIRONMENT`, **pas** selon le mode
de compilation Debug / Release :

| Fichier | Chargé quand | Contenu |
|---|---|---|
| `appsettings.json` | toujours | valeurs communes |
| `appsettings.Development.json` | `ASPNETCORE_ENVIRONMENT=Development` | serveur de démo, IRIS local (jamais publié) |
| `appsettings.Production.json` | `Production`, ou variable absente | Kepware de production `opc.tcp://10.0.1.98:49320` |
| variables d'environnement (`OpcUa__EndpointUrl`...) | toujours, priorité maximale | secrets, surcharges propres à un serveur |

La publication Release écrit `ASPNETCORE_ENVIRONMENT=Production` dans le `web.config` généré pour IIS
(propriété `EnvironmentName` du `.csproj`). Au démarrage, le journal affiche l'environnement et le serveur OPC UA utilisés :
`Environnement : Production, serveur OPC UA : opc.tcp://10.0.1.98:49320`.

**Déploiement IIS**
- Le dossier `pki` est créé à côté de la DLL : le compte du pool d'applications (`IIS AppPool\<nom du pool>`) doit pouvoir y écrire.
- Le serveur de production a son propre certificat client : l'approuver dans Kepware (*Trusted Clients*) au premier démarrage.
  Côté API, `AutoAcceptUntrustedCertificates` vaut `false` en production : déplacer le certificat Kepware de `pki\rejected\certs`
  vers `pki\trusted\certs`, puis recycler le pool.
- Chaîne de connexion IRIS, clés d'API, compte Kepware : à définir en variables d'environnement, dans le `web.config` du serveur
  (`<environmentVariable name="Acquisition__ConnectionString" value="..." />`) ou dans *Éditeur de configuration* IIS, pas dans le dépôt.
- Pour lire les journaux sous IIS : `stdoutLogEnabled="true"` dans le `web.config` (dossier `logs` à créer).

## Endpoints

| Méthode | Route | Rôle |
|---|---|---|
| GET | `/api/server/status` | Connexion, sécurité, état et horloge du serveur, espaces de noms |
| GET | `/api/nodes/browse?nodeId=i=85` | Enfants d'un nœud (Objects par défaut), avec type de données, droits d'accès et présence d'enfants |
| GET | `/api/nodes/browse/variables?nodeId=...&maxDepth=12&maxNodes=3000&format=csv` | Exploration complète : liste plate des variables (NodeId, nom, chemin, type, type Excel, accès), mêmes règles que `opcua_browse.py` |
| GET | `/api/nodes/browse/tree?nodeId=i=85&depth=3&maxNodes=2000` | Arborescence sur plusieurs niveaux (JSON imbriqué, propriété `children`) |
| GET | `/api/nodes/details?nodeId=...` | Classe, nom, type, droits d'accès et valeur d'un nœud |
| GET | `/api/nodes/value?nodeId=...` | Lecture d'une valeur |
| GET | `/api/nodes/values?nodeId=...&nodeId=...` | Lecture de plusieurs valeurs en GET (Excel / Power Query) |
| POST | `/api/nodes/read` | Lecture groupée `{ "nodeIds": [...] }` |
| POST | `/api/nodes/write` | Écriture groupée `{ "items": [{ "nodeId", "value" }] }` |
| POST | `/api/nodes/call` | Appel de méthode `{ "objectId", "methodId", "inputArguments": [...] }` |
| GET | `/api/subscriptions/stream?nodeId=...&nodeId=...` | Flux temps réel (Server-Sent Events) |
| GET | `/api/subscriptions/hub` | État de l'abonnement partagé du hub SignalR |
| WS | `/hubs/opcua` | Hub SignalR temps réel (voir plus bas) |
| GET | `/api/acquisition/status` | État de l'acquisition (compteurs, tampon, erreurs, état par nœud) |
| GET / PUT / DELETE | `/api/acquisition/nodes` | Liste des nœuds enregistrés en base (ajout, modification, retrait) |
| GET | `/api/acquisition/samples?nodeId=...&from=...&to=...&format=csv` | Export des échantillons enregistrés |
| GET | `/api/acquisition/history?nodeId=...&from=...&to=...&stepMs=60000` | Historique décompressé (trous deadband reconstitués, interruptions signalées), prêt pour un graphe |
| GET | `/api/acquisition/outages?from=...&to=...&source=OpcUa` | Journal des interruptions (OPC UA, IRIS, arrêt de l'API, pertes d'échantillons) |
| GET | `/api/acquisition/outages/active` | Interruptions en cours |
| GET | `/health` | Healthy / Degraded (reconnexion) / Unhealthy |

**NodeId** : `ns=2;s=Machine.Temp`, `i=2258`, ou `nsu=<uri de l'espace de noms>;s=Machine.Temp`
(la forme `nsu=` est recommandée : l'index `ns` peut changer au redémarrage du serveur).
Penser à encoder le NodeId dans l'URL (`;` et `=`).

**Écriture** : la valeur JSON est convertie vers le type réel du nœud (lu sur le serveur) :
`22.5` vers Float, `"42"` vers Int32, `[1,2,3]` vers Int16[], etc. Chaque élément renvoie son propre code OPC UA
(`Good`, `BadNotWritable`, `BadTypeMismatch`...).

**Temps réel** : côté navigateur, `new EventSource("/api/subscriptions/stream?nodeId=...")`.
Un abonnement OPC UA est créé pour chaque flux et supprimé à la déconnexion du client.

**Erreurs** : réponses `ProblemDetails` avec le code OPC UA dans `opcUaStatus`.
400 (NodeId ou valeur invalide), 403 (accès refusé), 404 (nœud inconnu), 503 (serveur indisponible / reconnexion), 502 (autre erreur OPC UA).

## Temps réel avec SignalR (`/hubs/opcua`)

En plus du flux SSE, l'API expose un hub SignalR. Différences avec SSE :

- **abonnement à la volée** : le client ajoute ou retire des nœuds sur la même connexion, sans la rouvrir ;
- **un seul abonnement OPC UA partagé** : chaque nœud n'est monitoré qu'une fois, quel que soit le nombre
  de clients qui l'écoutent (compteur de références). Le monitored item est supprimé quand plus personne n'écoute ;
- **groupes SignalR par nœud** (`node:{nodeId}`) : chaque changement n'est envoyé qu'aux clients concernés ;
- **dernière valeur connue** renvoyée immédiatement à un client qui rejoint un nœud déjà suivi ;
- **écriture** possible par le hub (refusée avec une clé en lecture seule) ;
- l'abonnement partagé est recréé automatiquement après une perte de la session OPC UA, sans action des clients.

| Méthode du hub | Rôle |
|---|---|
| `Subscribe(nodeIds[])` | S'abonne à des nœuds. Retourne pour chacun `{ nodeId, ok, status, lastValue }` (`status` : `Good`, `Pending` si le serveur OPC UA est momentanément indisponible, ou un code `Bad...` si le nœud est refusé) |
| `SubscribeEquipment(nodeId, maxVariables?)` | S'abonne à toutes les variables sous un équipement (même exploration que `/api/nodes/browse/variables`). Retourne `{ variables, results }` : pratique pour remplir une grille |
| `Unsubscribe(nodeIds[])` / `UnsubscribeAll()` | Se désabonne (retourne les nœuds retirés) |
| `GetSubscriptions()` | Nœuds suivis par la connexion |
| `Read(nodeIds[])` | Lecture ponctuelle (comme `POST /api/nodes/read`) |
| `Write(items[])` | Écriture `[{ nodeId, value }]` (comme `POST /api/nodes/write`) |

Message envoyé par le serveur : **`DataChange`** `{ nodeId, value, statusCode, isGood, sourceTimestamp }`.
À la déconnexion, les abonnements du client sont libérés automatiquement.
Diagnostic : `GET /api/subscriptions/hub` (nœuds suivis, nombre de clients par nœud).

**Authentification** : la même clé d'API que l'API REST, au choix `?apiKey=` dans l'URL du hub,
`accessTokenFactory` (en-tête `Authorization: Bearer` / `?access_token=` en WebSocket) ou l'en-tête `X-Api-Key`
(client .NET uniquement : un navigateur ne peut pas ajouter d'en-tête à une WebSocket).
Une clé est lue une fois à l'ouverture de la connexion.

**CORS** : pour un client navigateur sur un autre domaine, ajouter son origine dans `Cors:AllowedOrigins`.

Réglages (section `Realtime`, tous facultatifs) :

| Clé | Défaut | Rôle |
|---|---|---|
| `PublishingIntervalMs` | `OpcUa:DefaultPublishingIntervalMs` | Intervalle de publication de l'abonnement partagé |
| `SamplingIntervalMs` | = publication | Intervalle d'échantillonnage des nœuds |
| `MaxNodesPerConnection` | 5000 | Nombre maximal de nœuds par connexion |
| `SupervisionIntervalMs` | 5000 | Vérification de l'abonnement (recréation après reconnexion OPC UA) |

Remarque : le partage se fait sur le texte exact du NodeId. `ns=2;s=Temp` et `nsu=...;s=Temp` désignent
le même nœud mais donnent deux monitored items : utiliser la même forme dans toutes les applications.

### Client JavaScript (`@microsoft/signalr`) avec une grille Telerik / Kendo

```html
<script src="https://cdn.jsdelivr.net/npm/@microsoft/signalr@11.0.0/dist/browser/signalr.min.js"></script>
<script type="module">
  const connection = new signalR.HubConnectionBuilder()
    .withUrl("https://passerelle-opc/hubs/opcua", { accessTokenFactory: () => "<clé d'API>" })
    .withAutomaticReconnect()
    .build();

  // Mise à jour de la ligne de la grille correspondant au nœud (dataSource Kendo dont l'id est nodeId).
  connection.on("DataChange", change => {
    const grid = $("#grid").data("kendoGrid");
    const row = grid.dataSource.get(change.nodeId);
    if (row) {
      row.set("value", change.value);
      row.set("statusCode", change.statusCode);
      row.set("sourceTimestamp", change.sourceTimestamp);
    }
  });

  // Après une reconnexion SignalR, la connexion est nouvelle : il faut se réabonner.
  const nodes = ["ns=2;s=Canal1.Automate1.Temp", "ns=2;s=Canal1.Automate1.Pression"];
  connection.onreconnected(() => connection.invoke("Subscribe", nodes));

  await connection.start();
  const results = await connection.invoke("Subscribe", nodes);
  results.filter(r => !r.ok).forEach(r => console.warn("Refusé :", r.nodeId, r.status));

  // Ou toutes les variables d'un équipement :
  // const eq = await connection.invoke("SubscribeEquipment", "ns=2;s=Canal1.Automate1", null);
  // grid.dataSource.data(eq.variables.map(v => ({ nodeId: v.nodeId, name: v.name, value: null })));

  // Écriture (clé en lecture/écriture) :
  // await connection.invoke("Write", [{ nodeId: "ns=2;s=Canal1.Automate1.Consigne", value: 42 }]);
  // Désabonnement à la volée :
  // await connection.invoke("Unsubscribe", ["ns=2;s=Canal1.Automate1.Pression"]);
</script>
```

Le modèle de la grille doit déclarer `nodeId` comme identifiant (`.Model(m => m.Id("nodeId"))` avec les helpers
Telerik UI for ASP.NET Core, ou `schema.model.id: "nodeId"` en JavaScript) pour que `dataSource.get()` retrouve la ligne.

### Client .NET (`Microsoft.AspNetCore.SignalR.Client`)

Pour une application ASP.NET Core qui relaie les valeurs vers son propre hub, ou une appli Blazor / console :

```csharp
using Microsoft.AspNetCore.SignalR.Client;

var connection = new HubConnectionBuilder()
    .WithUrl("https://passerelle-opc/hubs/opcua", o => o.Headers.Add("X-Api-Key", "<clé d'API>"))
    .WithAutomaticReconnect()
    .Build();

connection.On<DataChange>("DataChange", c => Console.WriteLine($"{c.NodeId} = {c.Value} ({c.StatusCode})"));

string[] nodes = ["ns=2;s=Canal1.Automate1.Temp", "ns=2;s=Canal1.Automate1.Pression"];
connection.Reconnected += _ => connection.InvokeAsync("Subscribe", nodes); // nouvelle connexion : on se réabonne

await connection.StartAsync();
await connection.InvokeAsync("Subscribe", nodes);

// Écriture
await connection.InvokeAsync("Write", new[] { new { nodeId = "ns=2;s=Canal1.Automate1.Consigne", value = 42 } });

public sealed record DataChange(string NodeId, System.Text.Json.JsonElement? Value, string StatusCode, bool IsGood, DateTime? SourceTimestamp);
```

## Transmettre l'API aux applications consommatrices

Trois éléments, du plus général au plus intégré :

| Élément | Emplacement | Pour qui |
|---------|-------------|----------|
| Spec OpenAPI 3.0 | `openapi/opcuagateway-api.json` | tout langage (NSwag, Kiota, OpenAPI Generator, Postman, Power Query...) |
| Contrats partagés | `src/OpcUaGateway.Contracts` (package `OpcUaGateway.Contracts`) | applications .NET : DTO, hub SignalR, format SSE |
| Client C# typé | `src/OpcUaGateway.Client` (package `OpcUaGateway.Client`) | applications .NET : REST, SSE et SignalR prêts à l'emploi |

Exemple complet (REST + SSE + SignalR) : `samples/OpcUaGateway.ClientSample`, à lancer avec le serveur de démo et l'API démarrés :

```bash
dotnet run --project samples/OpcUaGateway.ClientSample -- http://localhost:5145 - "ns=2;s=Demo.Temperature" "ns=2;s=Demo.Counter"
```

(2e argument : la clé d'API, ou `-` sans clé.)

### Spec OpenAPI générée au build

Chaque `dotnet build` de l'API régénère `openapi/opcuagateway-api.json` (package `Microsoft.Extensions.ApiDescription.Server`,
réglages dans `src/OpcUaGateway.Api/OpenApi/OpenApiSetup.cs`). Le fichier est versionné : toute évolution du contrat
apparaît dans la revue de code. Pendant cette génération, l'application est construite sans démarrer ses services de fond
(pas de connexion OPC UA ni IRIS). La même spec est servie à l'exécution sur `/openapi/v1.json` (Development).

Chaque opération a un `operationId` stable `Contrôleur_Action` (ex. `Nodes_ReadValues`), qui donne le nom des méthodes
des clients générés, et la clé d'API est déclarée (schéma `ApiKey`, en-tête `X-Api-Key`).

### Projet Contracts

Les DTO de l'API (`NodeValueDto`, `WriteValuesRequest`, `AcquisitionNode`, `DataChangeDto`...) sont définis dans
`OpcUaGateway.Contracts`, référencé par l'API : un seul endroit, impossible de diverger. Il contient aussi :

- `OpcUaHubContract` : route `hubs/opcua`, noms des méthodes (`Methods.Subscribe`...) et du message `Events.DataChange` ;
- `IOpcUaHub` (implémentée par le hub) et `IOpcUaHubClient` (messages serveur vers client) ;
- `SseStream` : route, paramètres et événement `datachange` du flux SSE, `BuildUrl(...)` ;
- `ApiKey` : en-tête `X-Api-Key`, paramètres `apiKey` et `access_token`.

Cible .NET 8, sans dépendance externe.

### Client C# généré (NSwag)

`OpcUaGateway.Client` est généré par NSwag (`NSwag.MSBuild`, configuration `src/OpcUaGateway.Client/nswag.json`)
à partir de la spec versionnée, dans `Generated/OpcUaGatewayClient.g.cs` (versionné lui aussi). Il est régénéré
automatiquement au build quand la spec change ; la solution compile l'API avant le client. Les DTO ne sont pas
régénérés : le client utilise ceux de `OpcUaGateway.Contracts`.

```csharp
builder.Services.AddOpcUaGatewayClient(new Uri("https://serveur/opcua-gateway/"), apiKey);
// injecte INodesClient, IServerClient, IAcquisitionClient, ISubscriptionsClient

var valeurs = await nodes.ReadValuesAsync(new ReadValuesRequest(["ns=2;s=Canal1.Automate1.Temp"]));

await foreach (var change in subscriptions.StreamDataChangesAsync(["ns=2;s=Canal1.Automate1.Temp"], cancellationToken: ct))
{
    // DataChangeDto
}

await using var hub = OpcUaHubConnection.Create(new Uri("https://serveur/opcua-gateway/"), apiKey);
hub.DataChange += c => Console.WriteLine($"{c.NodeId} = {c.Value}");
await hub.StartAsync();
await hub.Subscribe(["ns=2;s=Canal1.Automate1.Temp"]);
```

Les erreurs HTTP lèvent `GatewayApiException` (`StatusCode`, `Response` = corps ProblemDetails).

### Publier les packages NuGet

```bash
dotnet pack src/OpcUaGateway.Contracts -c Release -o ./packages
dotnet pack src/OpcUaGateway.Client    -c Release -o ./packages
dotnet nuget push "./packages/*.nupkg" --source <flux NuGet interne> --api-key <clé>
```

Un dossier partagé (`dotnet nuget add source \\serveur\nuget`) ou un flux Azure Artifacts / GitHub Packages suffit.
Augmenter `<Version>` dans les deux `.csproj` à chaque évolution du contrat.

## Configuration (`appsettings.json`, section `OpcUa`)

| Clé | Défaut | Rôle |
|---|---|---|
| `EndpointUrl` | `opc.tcp://localhost:4840` | Adresse du serveur |
| `UseSecurity` | `true` | Choisit l'endpoint le plus sécurisé (SignAndEncrypt). `false` = SecurityMode None |
| `AutoAcceptUntrustedCertificates` | `false` (`true` en Development) | Accepte automatiquement le certificat serveur |
| `RejectSha1SignedCertificates` | `true` (`false` en Development) | Refuse les certificats serveur signés en SHA1 |
| `MinimumCertificateKeySize` | `2048` | Taille de clé minimale du certificat serveur |
| `UserName` / `Password` | vide | Authentification utilisateur OPC UA (anonyme si vide) |
| `PkiRoot` | `pki` | Magasins de certificats (`own`, `trusted`, `issuer`, `rejected`) |
| `SessionTimeoutMs`, `OperationTimeoutMs`, `ReconnectPeriodMs`, `DefaultPublishingIntervalMs` | | Délais |

`Cors:AllowedOrigins` : origines autorisées pour un front web appelant l'API depuis le navigateur.

Ne pas stocker le mot de passe en clair : utiliser `dotnet user-secrets`, des variables d'environnement
(`OpcUa__Password`) ou un coffre (Azure Key Vault...).

## Acquisition de données vers InterSystems IRIS

Un service en tâche de fond enregistre dans IRIS les valeurs d'une liste de nœuds, pour les statistiques,
le reporting ou l'entraînement de modèles.

**Fonctionnement**
1. La liste des nœuds est stockée dans IRIS (table `OpcUa.AcqNode`) et se gère par l'API : elle survit aux redémarrages.
2. L'API crée un abonnement OPC UA dédié. Chaque nœud a sa période d'échantillonnage et un deadband optionnel :
   le serveur (Kepware) n'envoie une valeur que si elle a varié de plus que le seuil, ce qui réduit fortement le volume.
3. Les échantillons passent par un tampon mémoire puis sont écrits **par lots** (500 lignes ou toutes les secondes, dans une transaction).
4. Si IRIS est indisponible, le lot est réessayé (attente progressive jusqu'à 30 s) pendant que le tampon continue de se remplir
   (200 000 échantillons par défaut ; au-delà, les plus anciens sont perdus et comptés dans `samplesDropped`).
5. Après une coupure OPC UA, l'abonnement est recréé automatiquement (vérification toutes les 5 s).

**Configurer les nœuds**

```http
PUT /api/acquisition/nodes
{ "nodeId": "ns=2;s=Channel1.Device1.Temperature", "displayName": "Température four",
  "samplingIntervalMs": 500, "deadbandType": "Absolute", "deadbandValue": 0.1 }
```

- `deadbandType` : `None` (chaque changement), `Absolute` (seuil dans l'unité du tag) ou `Percent` (% de la plage EURange, si le tag la définit).
- `enabled: false` suspend un nœud sans le supprimer. `PUT /api/acquisition/nodes/batch` accepte une liste.
- `DELETE /api/acquisition/nodes?nodeId=...` retire le nœud de l'acquisition **sans le supprimer** : la ligne `AcqNode` est gardée
  (`Enabled = 0`, `RemovedUtc` renseigné), ses échantillons restent consultables par NodeId (`samples`, `history`) et un
  `PUT` du même NodeId le réactive avec la même clé. Un échantillon `BadOutOfService` est enregistré au retrait (et à la
  désactivation par `enabled: false`) : l'historique décompressé ne prolonge pas la dernière valeur au-delà de l'arrêt.
  `GET /api/acquisition/nodes?includeRemoved=true` liste aussi les nœuds retirés.
- `DELETE /api/acquisition/nodes?nodeId=...&purge=true` supprime définitivement le nœud **et** ses échantillons.
- Échantillons orphelins (nœuds supprimés physiquement par une version précédente) : `GET /api/acquisition/orphans` les liste
  par ancienne clé, `POST /api/acquisition/orphans/{nodeKey}/attach?nodeId=...` les rattache à un nœud existant
  (au besoin, le créer d'abord par `PUT` avec `enabled: false`).
- `GET /api/acquisition/status` indique pour chaque nœud s'il est accepté par le serveur (`BadNodeIdUnknown` si le tag n'existe pas).
- `samplingIntervalMs` est la période d'enregistrement : l'API n'écrit pas plus d'une valeur par période. Un serveur OPC UA
  peut en effet notifier plus souvent que la période demandée : Kepware transmet chaque nouvelle valeur lue sur l'équipement,
  dont la scrutation peut être plus rapide (autre client sur le même tag, mode de scrutation de l'équipement autre que
  *Respect client-specified scan rate*). Si le serveur révise la période, un avertissement est journalisé et
  `revisedSamplingIntervalMs` apparaît dans `GET /api/acquisition/status`.
- Ces routes de modification exigent une clé d'API en lecture-écriture.

**Schéma IRIS** (créé automatiquement au démarrage, schéma SQL configurable via `Acquisition:Schema`) :

```sql
CREATE TABLE OpcUa.AcqNode (
    NodeKey INTEGER IDENTITY, NodeId VARCHAR(1024) COLLATE EXACT NOT NULL UNIQUE, DisplayName VARCHAR(256),
    SamplingIntervalMs INTEGER, DeadbandType VARCHAR(16), DeadbandValue DOUBLE, Enabled BIT, CreatedUtc POSIXTIME,
    RemovedUtc POSIXTIME)          -- retrait de l'acquisition (colonne ajoutée automatiquement sur une base existante)

CREATE TABLE OpcUa.Sample (
    NodeKey    INTEGER NOT NULL,     -- référence AcqNode.NodeKey
    SourceTime POSIXTIME NOT NULL,   -- horodatage de l'automate, UTC, microseconde
    ServerTime POSIXTIME,            -- horodatage Kepware, UTC
    NumValue   DOUBLE,               -- valeurs numériques et booléennes (0/1)
    TextValue  VARCHAR(32000),       -- texte, tableaux et structures en JSON
    StatusCode BIGINT NOT NULL,      -- code qualité OPC UA (0 = Good)
    IsGood     BIT NOT NULL)
CREATE INDEX SampleNodeTimeIdx ON OpcUa.Sample (NodeKey, SourceTime)
```

Format « long » (une ligne par échantillon) : il accepte n'importe quel nombre de tags sans changer le schéma.
Pour un jeu de données d'apprentissage « large » (une colonne par tag, pas de temps régulier), ré-échantillonner
côté Python (`pandas.pivot_table` + `resample`) ou en SQL par fenêtre de temps. Exemple de moyenne par minute :

```sql
SELECT n.NodeId, DATEADD('mi', DATEDIFF('mi', '2000-01-01', s.SourceTime), '2000-01-01') AS Periode,
       AVG(s.NumValue) AS Moyenne, MIN(s.NumValue) AS Mini, MAX(s.NumValue) AS Maxi, COUNT(*) AS Nb
FROM OpcUa.Sample s JOIN OpcUa.AcqNode n ON n.NodeKey = s.NodeKey
WHERE s.IsGood = 1 AND s.SourceTime >= '2026-12-01'
GROUP BY n.NodeId, DATEADD('mi', DATEDIFF('mi', '2000-01-01', s.SourceTime), '2000-01-01')
```

Pistes pour les gros volumes : index columnar sur `NumValue` (`CREATE COLUMNAR INDEX ...`) pour accélérer les agrégations,
purge ou archivage périodique des anciennes données, et IntegratedML ou Embedded Python d'IRIS pour entraîner des modèles sur place.

**Export** : `GET /api/acquisition/samples?nodeId=...&from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z&format=csv`
(JSON par défaut, 100 000 lignes maximum par appel, paramètre `limit`).

### Journal des interruptions (`OpcUa.ConnectionLog`)

En deadband, l'absence d'échantillon signifie « la valeur n'a pas bougé »... sauf si l'acquisition était interrompue.
Pour ne pas confondre les deux, chaque interruption est enregistrée avec son début, sa fin, sa durée, sa source et sa cause :

| Source | Détection | Fin |
|---|---|---|
| `OpcUa` | keep-alive en échec, connexion impossible | reconnexion automatique ou nouvelle session |
| `Iris` | échec de connexion ou d'écriture (échantillons, journal, signe de vie toutes les 15 s) | première écriture réussie |
| `Service` | API arrêtée : du dernier signe de vie (`OpcUa.ServiceState`) au redémarrage ; la cause distingue arrêt propre et arrêt inattendu (plantage, recyclage IIS) | redémarrage |
| `DataLoss` | échantillons perdus (tampon plein pendant une longue coupure IRIS, arrêt avec la base indisponible) ; la période couvre leurs horodatages | |

Les interruptions sont gardées en mémoire et écrites dès que la base répond : une coupure IRIS est enregistrée à son retour.
Une ligne avec `EndTime` NULL est une interruption en cours ; au redémarrage, celles restées ouvertes sont clôturées au dernier signe de vie.
Une coupure IRIS seule ne fait pas perdre de données (tampon mémoire) : seules les pertes effectives apparaissent en `DataLoss`.

```sql
CREATE TABLE OpcUa.ConnectionLog (
    EventId VARCHAR(36) NOT NULL UNIQUE, SourceName VARCHAR(16) NOT NULL,   -- OpcUa, Iris, Service, DataLoss
    StartTime POSIXTIME NOT NULL, EndTime POSIXTIME, DurationSec DOUBLE,
    Cause VARCHAR(2000), EndCause VARCHAR(2000))
CREATE INDEX ConnectionLogStartIdx ON OpcUa.ConnectionLog (StartTime)
CREATE TABLE OpcUa.ServiceState (StateKey INTEGER NOT NULL UNIQUE, LastAliveTime POSIXTIME NOT NULL, CleanShutdown BIT NOT NULL)
```

Ces tables sont créées au démarrage si elles n'existent pas (aucune migration à faire sur une base existante).
Consultation : `GET /api/acquisition/outages?from=...&to=...` (7 derniers jours par défaut, filtre `source` répétable)
et `GET /api/acquisition/outages/active`.

### Historique décompressé (`/api/acquisition/history`)

`GET /api/acquisition/history?nodeId=...&from=2026-12-01T00:00:00Z&to=2026-12-02T00:00:00Z[&stepMs=60000]`

- **Valeur initiale** : la série démarre avec la dernière valeur enregistrée avant `from` (`NoData` s'il n'y en a pas).
- **Maintien deadband** : chaque valeur est maintenue jusqu'au changement suivant.
- **Interruptions** : à partir du début d'une interruption `OpcUa`, `Service` ou `DataLoss`, la valeur n'est **pas** maintenue :
  qualité `Gap`, valeur `null`, jusqu'au prochain échantillon (à la reconnexion, le serveur renvoie la valeur courante).
  Un échantillon reçu pendant l'interruption (valeurs mises en file par le serveur) fait foi.
  `includeIrisOutages=true` traite aussi les coupures IRIS comme des trous.
- **Qualité** : `Good`, `Uncertain` (valeur gardée), `Bad` (échantillon de mauvaise qualité, valeur inconnue), `Gap`, `NoData`.
- **Sans `stepMs`** : un point par changement d'état plus un point final à `to`, à tracer en escalier (*step-after*).
  **Avec `stepMs`** : un point tous les `stepMs` de `from` (inclus) à `to` (exclu), 100 000 points maximum.
- `sampleTime` donne l'horodatage de l'échantillon d'origine (différent de `time` quand la valeur est maintenue).
- `outages` liste les interruptions de la période, pour les afficher en zones grisées.
- Au-delà de 500 000 échantillons sur la période, `truncated` vaut `true` et la série s'arrête à `toUtc` (relancer à partir de là).

```json
{ "nodeId": "ns=2;s=Four.Temperature", "fromUtc": "2026-12-01T00:00:00Z", "toUtc": "2026-12-01T01:00:00Z",
  "stepMs": 600000, "sampleCount": 2, "truncated": false,
  "points": [
    { "time": "2026-12-01T00:00:00Z", "value": 182.5, "quality": "Good", "sampleTime": "2026-11-30T23:41:12Z" },
    { "time": "2026-12-01T00:10:00Z", "value": 183.1, "quality": "Good", "sampleTime": "2026-12-01T00:04:55Z" },
    { "time": "2026-12-01T00:20:00Z", "quality": "Gap" },
    { "time": "2026-12-01T00:30:00Z", "value": 181.9, "quality": "Good", "sampleTime": "2026-12-01T00:27:03Z" } ],
  "outages": [ { "source": "OpcUa", "startUtc": "2026-12-01T00:15:20Z", "endUtc": "2026-12-01T00:27:01Z",
                 "durationSeconds": 701, "cause": "Keep-alive en échec : BadNoCommunication", "endCause": "Reconnexion automatique" } ] }
```

Les valeurs `null` coupent la courbe dans la plupart des bibliothèques de graphes (Chart.js `spanGaps: false`,
Plotly `connectgaps: false`, Telerik/Kendo `missingValues: "gap"`). Client C# : `IAcquisitionClient.HistoryAsync(...)`.

**Configuration** (section `Acquisition`) :

| Clé | Défaut | Rôle |
|---|---|---|
| `Enabled` | `true` | Active le service |
| `ConnectionString` | vide (service inactif) | `Server=hote-iris;Port=1972;Namespace=USER;User ID=...;Password=...` |
| `Schema` | `OpcUa` | Schéma SQL des tables |
| `BatchSize` / `FlushIntervalMs` | 500 / 1000 | Taille et délai max d'un lot |
| `MaxBufferSize` | 200000 | Tampon mémoire si IRIS est indisponible |
| `PublishingIntervalMs` / `QueueSize` | 1000 / 100 | Abonnement OPC UA (la file par nœud évite de perdre des valeurs entre deux publications) |
| `EnforceSamplingInterval` | `true` | Au plus une valeur enregistrée par période d'échantillonnage du nœud, même si le serveur notifie plus souvent (la plus récente de la période est gardée, avec son horodatage ; un changement de qualité passe tout de suite) |
| `HeartbeatIntervalMs` | 15000 | Signe de vie de l'API dans `OpcUa.ServiceState` (précision des interruptions `Service`, détection des coupures IRIS) |
| `MaxHistorySamples` / `MaxHistoryPoints` | 500000 / 100000 | Limites de `/api/acquisition/history` |

Le compte IRIS doit pouvoir créer des tables dans le schéma au premier démarrage (ou créer les tables à l'avance
avec le script ci-dessus), puis lire et écrire dedans. Comme pour l'API, la chaîne de connexion se met en
variable d'environnement (`Acquisition__ConnectionString`) ou en user-secrets, pas dans le dépôt.

**Tester en local** avec IRIS Community dans Docker (c'est la configuration de `appsettings.Development.json`) :

```bash
docker run -d --name iris -p 1972:1972 -p 52773:52773 intersystems/iris-community:latest-em
# Au premier lancement, le mot de passe par défaut (_SYSTEM / SYS) est expiré :
docker exec iris bash -c "echo 'do ##class(Security.Users).UnExpireUserPasswords(\"*\")' | iris session iris -U %SYS"
```

Portail de gestion : http://localhost:52773/csp/sys/UtilHome.csp

## Sécurité de l'API : clés par client

Dès qu'au moins une clé est déclarée, toutes les routes `/api` et le hub `/hubs/opcua` exigent l'en-tête `X-Api-Key`
(ou `?apiKey=` pour `EventSource`, qui ne sait pas envoyer d'en-tête). `/health` reste ouvert.
Chaque client a sa propre clé, en lecture seule ou en lecture/écriture : une clé lecture seule
reçoit un 403 sur `/api/nodes/write` et `/api/nodes/call`, et une erreur sur la méthode `Write` du hub.

```json
"ApiSecurity": {
  "Keys": [
    { "Name": "excel-production", "Key": "<clé longue aléatoire>", "CanWrite": false },
    { "Name": "appli-web",        "Key": "<autre clé>",            "CanWrite": true }
  ]
}
```

Générer une clé : `openssl rand -base64 32` (ou `[Convert]::ToBase64String((1..32|%{Get-Random -Max 256}))` en PowerShell).
Ne pas versionner les clés : `dotnet user-secrets` en dev, variables d'environnement en production
(`ApiSecurity__Keys__0__Name`, `ApiSecurity__Keys__0__Key`, `ApiSecurity__Keys__0__CanWrite`).
Toujours exposer l'API en HTTPS (sinon la clé circule en clair).

Si plus tard il faut identifier les utilisateurs eux-mêmes (droits par personne, traçabilité des écritures),
le middleware peut être remplacé par une authentification JWT / Entra ID sans modifier les contrôleurs.

## Kepware

- Endpoint par défaut : `opc.tcp://<machine Kepware>:49320`. Vérifier dans *OPC UA Configuration Manager*
  (icône Kepware de la barre des tâches, onglet *Server Endpoints*) que l'endpoint est actif, avec
  `Basic256Sha256 / Sign and Encrypt`.
- **Approuver le certificat de l'API** : au premier essai Kepware refuse la connexion. Dans
  *OPC UA Configuration Manager*, onglet *Trusted Clients*, sélectionner le certificat `OpcUaGateway` et cliquer *Trust*.
  Côté API, le certificat de Kepware arrive dans `pki/rejected/certs` : le déplacer dans `pki/trusted/certs`
  (ou passer temporairement `AutoAcceptUntrustedCertificates` à `true`).
- **NodeId des tags** : `ns=2;s=<Canal>.<Équipement>.<Tag>`, par exemple `ns=2;s=Channel1.Device1.Tag1`.
  Utiliser `/api/nodes/browse` à partir de `i=85` (Objects) pour les retrouver.
- **Authentification** : Kepware accepte l'anonyme par défaut. Pour un compte, l'activer dans les propriétés du projet
  (*OPC UA* → *Allow anonymous login* = No) et renseigner `OpcUa:UserName` / `OpcUa:Password`
  avec un utilisateur créé dans *User Manager*.
- **Erreur `BadCertificatePolicyCheckFailed` / « SHA1 signed certificates are not trusted »** : le certificat de Kepware
  est signé en SHA1 (anciennes installations). Solution propre : régénérer le certificat d'instance dans
  *OPC UA Configuration Manager* → *Instance Certificates* → *Reissue Certificate* (SHA256), puis l'approuver à nouveau.
  En attendant : `OpcUa:RejectSha1SignedCertificates = false` (déjà le cas en Development), et si la clé fait moins de
  2048 bits, `OpcUa:MinimumCertificateKeySize = 1024`.
- **Sans sécurité** (`OpcUa:UseSecurity = false`) : connexion en SecurityMode None, comme un client de test configuré
  sans sécurité. À réserver au réseau isolé, les échanges circulent en clair.
- **Écriture** : le tag doit être en *Read/Write* dans Kepware, sinon l'API renvoie `BadNotWritable` / 403.

## Exploration des variables (équivalent de opcua_browse.py)

`GET /api/nodes/browse/variables` reprend le comportement du script Python d'exploration :

- départ depuis `Objects` (ou `nodeId=ns=2;s=Channel1` pour limiter à une branche) ;
- limites : profondeur 12 (`maxDepth`), 3000 variables (`maxNodes`) ; `truncated: true` si une limite est atteinte ;
- seuls les Object et Variable sont parcourus ; NodeId numériques (`i=...`, nœuds standard du serveur) ignorés ;
- nœuds dont le nom commence par `_` (ex. `_System`) ou contient « generic modbus » (casse ignorée, `_` = espace) ignorés avec leur sous-arborescence ;
- accès `Lecture`, `Ecriture`, `Lecture/Ecriture` ou `Aucun` : lecture d'après AccessLevel, écriture restreinte par
  UserAccessLevel (tags Kepware en *Client Access = Read Only*) ;
- `excelType` : `Float`, `Int`, `Bool`, `String` ou vide (DateTime, etc.), comme `mapper_type_excel`.

`format=csv` renvoie un fichier `Nodes_Disponibles.csv` (séparateur `;`, UTF-8 avec BOM) qui s'ouvre directement dans Excel.
Les nœuds d'un même niveau sont parcourus en requêtes groupées : beaucoup plus rapide que le script sur un gros serveur.

Le serveur de démo contient une branche `Channel1/Device1` de type Kepware, un dossier `_System` et un canal `Generic_Modbus`
pour vérifier ces règles.

## Excel (Power Query)

*Données* → *Obtenir des données* → *Requête vide*, puis dans l'éditeur avancé :

```m
let
    Base = "https://mon-serveur/api/nodes/values",
    Tags = {"ns=2;s=Channel1.Device1.Temperature", "ns=2;s=Channel1.Device1.Pression"},
    Query = Text.Combine(List.Transform(Tags, each "nodeId=" & Uri.EscapeDataString(_)), "&"),
    Source = Json.Document(Web.Contents(Base & "?" & Query, [Headers = [#"X-Api-Key" = "<clé lecture seule>"]])),
    Table = Table.FromRecords(Source),
    Result = Table.SelectColumns(Table, {"nodeId", "value", "statusCode", "sourceTimestamp"})
in
    Result
```

*Actualiser tout* relit les valeurs ; l'actualisation automatique se règle dans les propriétés de la requête
(toutes les N minutes). Pour du vrai temps réel, utiliser le flux SSE depuis une application web.

## Certificats

Au premier lancement, l'API crée son certificat client dans `pki/own`.
En production (`AutoAcceptUntrustedCertificates = false`) :

1. Le certificat du serveur est refusé puis copié dans `pki/rejected` : le déplacer dans `pki/trusted`.
2. Côté serveur OPC UA (automate, Kepware, etc.), approuver le certificat de l'API (`pki/own/certs`).

## Architecture

```
src/OpcUaGateway.Api
├── Controllers/            ServerController, NodesController, SubscriptionsController, AcquisitionController
├── Opc/
│   ├── OpcUaSessionManager       session partagée, certificat, keep-alive, reconnexion automatique
│   ├── OpcUaClientService        lecture / écriture / browse / détails / méthodes
│   ├── OpcUaSubscriptionService  abonnements OPC UA vers flux SSE
│   ├── VariantJson               conversions Variant <-> JSON
│   ├── OpcUaExceptionHandler     erreurs OPC UA vers ProblemDetails
│   └── OpcUaHealthCheck          /health
├── Acquisition/
│   ├── AcquisitionService        abonnement d'acquisition, tampon, écriture par lots, supervision
│   ├── ISampleStore              contrats de stockage : échantillons, journal des interruptions (autre base possible)
│   ├── IrisSampleStore           implémentation InterSystems IRIS (ADO.NET)
│   ├── OutageJournal             journal des interruptions (OPC UA, IRIS, arrêt de l'API, pertes), signe de vie
│   └── HistoryDecompressor       reconstitution des trous deadband en tenant compte des interruptions
├── Realtime/
│   ├── OpcUaHub                  hub SignalR /hubs/opcua (abonnement à la volée, lecture, écriture)
│   └── SharedSubscriptionManager abonnement OPC UA partagé, compteur de références par nœud, supervision
├── Security/ApiKeyMiddleware.cs
├── Options/OpcUaOptions.cs
├── OpenApi/OpenApiSetup.cs  réglages de la spec OpenAPI (operationId, clé d'API, OpenAPI 3.0)
src/OpcUaGateway.Contracts  DTO, contrat du hub SignalR, format SSE (package NuGet)
src/OpcUaGateway.Client     client typé : REST généré par NSwag, SSE, SignalR (package NuGet)
openapi/                    spec OpenAPI générée au build (versionnée)
samples/OpcUaGateway.ClientSample  exemple d'application consommatrice
tests/OpcUaGateway.Api.Tests tests unitaires (décompression, journal) : dotnet test
tools/OpcUaDemoServer       serveur OPC UA de test (variables simulées + méthode Add)
tools/OpcUaGateway.TestApp  application Blazor de test de l'API (REST, SSE, SignalR)
```

Une seule session OPC UA est partagée par toutes les requêtes HTTP (le SDK est thread-safe) :
c'est le modèle classique d'une passerelle. Pour se connecter à plusieurs serveurs, il suffit d'instancier
un `OpcUaSessionManager` par serveur (ex. dictionnaire nommé dans la configuration).
