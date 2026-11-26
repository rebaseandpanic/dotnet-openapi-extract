using Microsoft.AspNetCore.Mvc;

namespace RegistrationScopeApi.Controllers;

/// <summary>Item returned by a controller; its property names show the MVC naming policy.</summary>
public sealed class ItemDto
{
    /// <summary>Item identifier.</summary>
    public int ItemId { get; set; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>Item returned by a minimal API endpoint; its property names show the HTTP naming policy.</summary>
public sealed class MinimalItemDto
{
    /// <summary>Item identifier.</summary>
    public int ItemId { get; set; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>Items.</summary>
[ApiController]
[Route("api/items")]
public sealed class ItemsController : ControllerBase
{
    /// <summary>Returns one item.</summary>
    [HttpGet("{id}")]
    public ActionResult<ItemDto> Get(int id) => new ItemDto { ItemId = id };
}
