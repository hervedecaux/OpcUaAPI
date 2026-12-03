// Lève les ambiguïtés entre types ASP.NET Core et types du SDK OPC UA.
global using ISession = Opc.Ua.Client.ISession;
global using StatusCodes = Opc.Ua.StatusCodes;
global using HttpStatus = Microsoft.AspNetCore.Http.StatusCodes;
