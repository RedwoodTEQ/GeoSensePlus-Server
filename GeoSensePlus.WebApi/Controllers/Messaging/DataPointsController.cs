using GeoSensePlus.Core.Services;
using GeoSensePlus.Data.DatabaseModels.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace GeoSensePlus.WebApi.Controllers.Messaging;

public record CreatePointRequest(string Name, int GroupId, string? Description = null, double? ScalarValue = null);
public record UpdatePointRequest(string? Name = null, string? Description = null, double? ScalarValue = null);

/// <summary>
/// Manages data points of the state directory service.
/// </summary>
[ApiController]
[Route("api/data-points")]
public class DataPointsController : ControllerBase
{
    private readonly IDataPointService _service;
    ILogger<DataPointsController> _logger;

    public DataPointsController(ILogger<DataPointsController> logger, IDataPointService service)
    {
        _logger = logger;
        _service = service;
    }

    /// <summary>
    /// Creates a single data point with full attributes.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<DataPoint>> CreatePoint([FromBody] CreatePointRequest request)
    {
        try
        {
            var point = await _service.CreatePointAsync(request.Name, request.GroupId, request.Description, request.ScalarValue);
            return CreatedAtAction(nameof(GetPoint), new { id = point.Id }, point);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    /// <summary>
    /// Creates multiple points under a parent group by name.
    /// </summary>
    [HttpPost("batch")]
    public async Task<ActionResult<List<DataPoint>>> AddPoints([FromBody] AddPointsRequest request)
    {
        var result = await _service.AddPointsAsync(request.Names, request.GroupId);
        return Ok(result);
    }

    [HttpDelete]
    public async Task<IActionResult> RemovePoints([FromBody] int[] ids)
    {
        var result = await _service.RemovePointsAsync(ids);
        return result ? Ok() : NotFound();
    }

    [HttpPut("move")]
    public async Task<IActionResult> MovePoints([FromBody] MovePointsRequest request)
    {
        var result = await _service.MovePointsAsync(request.Ids, request.NewGroupId);
        return result ? Ok() : NotFound();
    }

    /// <summary>
    /// Updates the mutable attributes of a single data point: name, description and scalar value.
    /// Only provided (non-null) fields are updated; moving to another group is done via the move endpoint.
    /// </summary>
    [HttpPut("{id}")]
    public async Task<ActionResult<DataPoint>> UpdatePoint(int id, [FromBody] UpdatePointRequest request)
    {
        try
        {
            var point = await _service.UpdatePointAsync(id, request.Name, request.Description, request.ScalarValue);
            return point == null ? NotFound() : Ok(point);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    /// <summary>
    /// Gets a single data point by its <paramref name="id"/>.
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<DataPoint>> GetPoint(int id)
    {
        var point = await _service.GetPointByIdAsync(id);
        return point == null ? NotFound() : Ok(point);
    }

    [HttpGet("{id}/path")]
    public async Task<ActionResult<string>> GetPointPath(int id)
    {
        var path = await _service.GetFullPathOfPointAsync(id);
        return path == null ? NotFound() : Ok(path);
    }
}
