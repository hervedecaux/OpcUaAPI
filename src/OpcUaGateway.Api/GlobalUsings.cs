// Lève les ambiguïtés entre types ASP.NET Core et types du SDK OPC UA.
global using ISession = Opc.Ua.Client.ISession;
global using StatusCodes = Opc.Ua.StatusCodes;
global using HttpStatus = Microsoft.AspNetCore.Http.StatusCodes;

// DTO et contrats partagés avec les consommateurs (projet OpcUaGateway.Contracts).
global using OpcUaGateway.Contracts;
