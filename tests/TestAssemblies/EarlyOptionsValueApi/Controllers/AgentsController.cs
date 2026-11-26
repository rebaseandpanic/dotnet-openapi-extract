using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;

namespace EarlyOptionsValueApi.Controllers;

/// <summary>An agent; its property names show the JSON naming policy.</summary>
public sealed class AgentDto
{
    /// <summary>Identifier of the agent.</summary>
    public string AgentId { get; set; } = string.Empty;
}

/// <summary>Agents, version 1.0, versioned by URL segment.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/agents")]
public sealed class AgentsController : ControllerBase
{
    /// <summary>Gets one agent.</summary>
    [HttpGet("{id}")]
    public ActionResult<AgentDto> Get(string id) => new AgentDto { AgentId = id };
}
