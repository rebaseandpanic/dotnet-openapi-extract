using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;

namespace ReferencesFormsApi.Controllers;

/// <summary>Item; the Newtonsoft.Json attribute keeps that package a real reference of the assembly.</summary>
public sealed class ItemDto
{
    /// <summary>Item identifier.</summary>
    [JsonProperty("item_id")]
    public int ItemId { get; set; }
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
