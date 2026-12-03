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
```

Ensuite, ouvrir `http://localhost:5145/swagger` ou utiliser `src/OpcUaGateway.Api/OpcUaGateway.Api.http`.

En Development, l'API se connecte au serveur de démo (`opc.tcp://localhost:4840`).
Hors Development, elle vise Kepware (`opc.tcp://localhost:49320` par défaut) : adapter `OpcUa:EndpointUrl` dans `appsettings.json`.

## Endpoints

| Méthode | Route | Rôle |
|---|---|---|
| GET | `/api/server/status` | Connexion, sécurité, état et horloge du serveur, espaces de noms |
| GET | `/api/nodes/browse?nodeId=i=85` | Enfants d'un nœud (Objects par défaut) |
| GET | `/api/nodes/details?nodeId=...` | Classe, nom, type, droits d'accès et valeur d'un nœud |
| GET | `/api/nodes/value?nodeId=...` | Lecture d'une valeur |
| GET | `/api/nodes/values?nodeId=...&nodeId=...` | Lecture de plusieurs valeurs en GET (Excel / Power Query) |
| POST | `/api/nodes/read` | Lecture groupée `{ "nodeIds": [...] }` |
| POST | `/api/nodes/write` | Écriture groupée `{ "items": [{ "nodeId", "value" }] }` |
| POST | `/api/nodes/call` | Appel de méthode `{ "objectId", "methodId", "inputArguments": [...] }` |
| GET | `/api/subscriptions/stream?nodeId=...&nodeId=...` | Flux temps réel (Server-Sent Events) |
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

## Configuration (`appsettings.json`, section `OpcUa`)

| Clé | Défaut | Rôle |
|---|---|---|
| `EndpointUrl` | `opc.tcp://localhost:4840` | Adresse du serveur |
| `UseSecurity` | `true` | Choisit l'endpoint le plus sécurisé (SignAndEncrypt). `false` = SecurityMode None |
| `AutoAcceptUntrustedCertificates` | `false` (`true` en Development) | Accepte automatiquement le certificat serveur |
| `UserName` / `Password` | vide | Authentification utilisateur OPC UA (anonyme si vide) |
| `PkiRoot` | `pki` | Magasins de certificats (`own`, `trusted`, `issuer`, `rejected`) |
| `SessionTimeoutMs`, `OperationTimeoutMs`, `ReconnectPeriodMs`, `DefaultPublishingIntervalMs` | | Délais |

`Cors:AllowedOrigins` : origines autorisées pour un front web appelant l'API depuis le navigateur.

Ne pas stocker le mot de passe en clair : utiliser `dotnet user-secrets`, des variables d'environnement
(`OpcUa__Password`) ou un coffre (Azure Key Vault...).

## Sécurité de l'API : clés par client

Dès qu'au moins une clé est déclarée, toutes les routes `/api` exigent l'en-tête `X-Api-Key`
(ou `?apiKey=` pour `EventSource`, qui ne sait pas envoyer d'en-tête). `/health` reste ouvert.
Chaque client a sa propre clé, en lecture seule ou en lecture/écriture : une clé lecture seule
reçoit un 403 sur `/api/nodes/write` et `/api/nodes/call`.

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
- **Écriture** : le tag doit être en *Read/Write* dans Kepware, sinon l'API renvoie `BadNotWritable` / 403.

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
├── Controllers/            ServerController, NodesController, SubscriptionsController
├── Opc/
│   ├── OpcUaSessionManager       session partagée, certificat, keep-alive, reconnexion automatique
│   ├── OpcUaClientService        lecture / écriture / browse / détails / méthodes
│   ├── OpcUaSubscriptionService  abonnements OPC UA vers flux SSE
│   ├── VariantJson               conversions Variant <-> JSON
│   ├── OpcUaExceptionHandler     erreurs OPC UA vers ProblemDetails
│   └── OpcUaHealthCheck          /health
├── Security/ApiKeyMiddleware.cs
└── Options/OpcUaOptions.cs
tools/OpcUaDemoServer       serveur OPC UA de test (variables simulées + méthode Add)
```

Une seule session OPC UA est partagée par toutes les requêtes HTTP (le SDK est thread-safe) :
c'est le modèle classique d'une passerelle. Pour se connecter à plusieurs serveurs, il suffit d'instancier
un `OpcUaSessionManager` par serveur (ex. dictionnaire nommé dans la configuration).
