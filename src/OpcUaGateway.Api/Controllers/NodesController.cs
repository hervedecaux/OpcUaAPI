using Microsoft.AspNetCore.Mvc;
using OpcUaGateway.Api.Opc;

namespace OpcUaGateway.Api.Controllers;

/// <summary>
/// Accès aux nœuds OPC UA. Les NodeId contenant ';' et '=' sont passés en paramètre de requête
/// (ex. /api/nodes/value?nodeId=ns=2;s=Machine.Temp), à encoder en URL côté client.
/// </summary>
[ApiController]
[Route("api/nodes")]
public sealed class NodesController(OpcUaClientService opc, OpcUaExplorer explorer) : ControllerBase
{
    /// <summary>Lit la valeur d'un nœud.</summary>
    [HttpGet("value")]
    public async Task<ActionResult<NodeValueDto>> ReadValue([FromQuery] string nodeId, CancellationToken ct)
        => (await opc.ReadValuesAsync([nodeId], ct))[0];

    /// <summary>
    /// Lit plusieurs valeurs en GET (pratique pour Excel / Power Query) :
    /// /api/nodes/values?nodeId=ns=2;s=Canal1.Automate1.Temp&amp;nodeId=ns=2;s=Canal1.Automate1.Pression
    /// </summary>
    [HttpGet("values")]
    public async Task<ActionResult<IReadOnlyList<NodeValueDto>>> ReadValuesGet([FromQuery] string[] nodeId, CancellationToken ct)
    {
        if (nodeId.Length == 0)
        {
            return ValidationProblem("Au moins un paramètre nodeId est requis.");
        }
        return Ok(await opc.ReadValuesAsync(nodeId, ct));
    }

    /// <summary>Lit plusieurs valeurs en un seul appel au serveur.</summary>
    [HttpPost("read")]
    public async Task<ActionResult<IReadOnlyList<NodeValueDto>>> ReadValues([FromBody] ReadValuesRequest request, CancellationToken ct)
    {
        if (request.NodeIds is not { Count: > 0 })
        {
            return ValidationProblem("NodeIds est obligatoire.");
        }
        return Ok(await opc.ReadValuesAsync(request.NodeIds, ct));
    }

    /// <summary>
    /// Écrit une ou plusieurs valeurs. La valeur JSON est convertie vers le type OPC UA du nœud
    /// (ex. 42 vers Int16, "12.5" vers Float, [1,2,3] vers un tableau).
    /// </summary>
    [HttpPost("write")]
    public async Task<ActionResult<IReadOnlyList<WriteResultDto>>> WriteValues([FromBody] WriteValuesRequest request, CancellationToken ct)
    {
        if (request.Items is not { Count: > 0 })
        {
            return ValidationProblem("Items est obligatoire.");
        }
        return Ok(await opc.WriteValuesAsync(request.Items, ct));
    }

    /// <summary>Liste les enfants d'un nœud (par défaut le dossier Objects, i=85).</summary>
    [HttpGet("browse")]
    public async Task<ActionResult<BrowseResultDto>> Browse([FromQuery] string nodeId = "i=85", [FromQuery] bool allReferences = false, CancellationToken ct = default)
        => await opc.BrowseAsync(nodeId, allReferences, ct);

    /// <summary>
    /// Parcourt l'arborescence sur plusieurs niveaux (arbre JSON imbriqué, propriété "children").
    /// depth : nombre de niveaux (1 à 10, défaut 3) ; maxNodes : nombre maximal de nœuds renvoyés (défaut 2000).
    /// Exemple Kepware : /api/nodes/browse/tree?nodeId=ns=2;s=Channel1&amp;depth=2
    /// </summary>
    [HttpGet("browse/tree")]
    public async Task<ActionResult<BrowseTreeDto>> BrowseTree(
        [FromQuery] string nodeId = "i=85",
        [FromQuery] int depth = 3,
        [FromQuery] int maxNodes = 2000,
        CancellationToken ct = default)
        => await opc.BrowseTreeAsync(nodeId, depth, maxNodes, ct);

    /// <summary>
    /// Exploration complète : liste plate de toutes les variables (NodeId, nom, chemin, type, type Excel, accès),
    /// avec les mêmes règles que le script opcua_browse.py : profondeur 12, 3000 variables, nœuds "_..." et
    /// "Generic Modbus" ignorés, NodeId numériques ignorés. format=csv pour un fichier directement ouvrable dans Excel.
    /// </summary>
    [HttpGet("browse/variables")]
    [Produces("application/json", "text/csv")]
    [ProducesResponseType<VariableExplorationDto>(HttpStatus.Status200OK, "application/json")]
    public async Task<IActionResult> BrowseVariables(
        [FromQuery] string? nodeId = null,
        [FromQuery] int maxDepth = OpcUaExplorer.DefaultMaxDepth,
        [FromQuery] int maxNodes = OpcUaExplorer.DefaultMaxVariables,
        [FromQuery] string format = "json",
        CancellationToken ct = default)
    {
        var result = await explorer.ExploreVariablesAsync(nodeId, maxDepth, maxNodes, ct);
        if (!string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            return Ok(result);
        }

        static string Csv(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder("NodeId;Nom;Chemin;Type;TypeExcel;Acces\n");
        foreach (var v in result.Variables)
        {
            sb.Append(string.Join(';', Csv(v.NodeId), Csv(v.Name), Csv(v.Path), v.DataType, v.ExcelType, v.Access)).Append('\n');
        }
        // BOM UTF-8 pour qu'Excel affiche correctement les accents.
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv; charset=utf-8", "Nodes_Disponibles.csv");
    }

    /// <summary>Attributs principaux d'un nœud (classe, nom, type, droits d'accès, valeur).</summary>
    [HttpGet("details")]
    public async Task<ActionResult<NodeDetailsDto>> Details([FromQuery] string nodeId, CancellationToken ct)
        => await opc.GetNodeDetailsAsync(nodeId, ct);

    /// <summary>Appelle une méthode OPC UA. Les arguments sont typés d'après la définition de la méthode.</summary>
    [HttpPost("call")]
    public async Task<ActionResult<CallResultDto>> Call([FromBody] MethodCallRequest request, CancellationToken ct)
        => await opc.CallMethodAsync(request, ct);
}
