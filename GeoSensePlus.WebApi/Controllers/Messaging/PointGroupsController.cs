using GeoSensePlus.Core.Services;
using GeoSensePlus.Data.DatabaseModels.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace GeoSensePlus.WebApi.Controllers.Messaging;

public record ApplyTemplateRequest(int TemplateId, string Name, int Number = 1);

/// <summary>
/// Manages point groups of the state directory service.
/// </summary>
[ApiController]
[Route("api/point-groups")]
public class PointGroupsController : ControllerBase
{
    private readonly IPointGroupService _groupService;
    private readonly IDataPointService _pointService;
    ILogger<PointGroupsController> _logger;

    public PointGroupsController(ILogger<PointGroupsController> logger, IPointGroupService groupService, IDataPointService pointService)
    {
        _logger = logger;
        _groupService = groupService;
        _pointService = pointService;
    }

    [HttpPost]
    public async Task<ActionResult<PointGroup>> AddGroup([FromBody] AddGroupRequest request)
    {
        var group = await _groupService.AddGroupAsync(request.Name, request.ParentId);
        return Ok(group);
    }

    /// <summary>
    /// Applies a point group template: materializes the template's root node, with all its child groups
    /// and data points, as child group(s) under the group <paramref name="id"/>. The root group's name
    /// comes from the request, not from the template. When number is 1, the group is named accordingly
    /// (a " (k)" postfix is appended on conflict with an existing child group); when number is greater
    /// than 1, that many groups are created, named "name 1" ... "name n" (same postfix rule per instance).
    /// </summary>
    [HttpPost("{id}/apply-template")]
    public async Task<ActionResult<List<PointGroup>>> ApplyTemplate(int id, [FromBody] ApplyTemplateRequest request)
    {
        var groups = await _groupService.ApplyTemplateAsync(request.TemplateId, id, request.Name, request.Number);
        return groups == null ? NotFound() : Ok(groups);
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> RemoveGroup(int id, [FromQuery] bool deleteWithChildren = false, [FromQuery] bool cascade = true)
    {
        var result = await _groupService.RemoveGroupAsync(id, deleteWithChildren, cascade);
        return result ? Ok() : NotFound();
    }

    [HttpPut("{id}/move")]
    public async Task<IActionResult> MoveGroup(int id, [FromBody] MoveGroupRequest request)
    {
        var success = await _groupService.MoveGroupAsync(id, request.NewParentId);
        return success ? Ok() : NotFound();
    }

    [HttpGet("{id}/path")]
    public async Task<ActionResult<string>> GetGroupPath(int id)
    {
        var path = await _groupService.GetFullPathOfGroupAsync(id);
        return path == null ? NotFound() : Ok(path);
    }

    /// <summary>
    /// Subscribes the group's path followed by "/+" as an MQTT topic filter on all outbound MQTT clients,
    /// the current ones and every one connected later. Each message published to the group's path followed by
    /// "/" and a point name updates the value of the group's direct point with that name.
    /// </summary>
    [HttpPost("{id}/subscribe")]
    public async Task<ActionResult<PointGroupSubscription>> Subscribe(int id)
    {
        var subscription = await _groupService.SubscribeAsync(id);
        return subscription == null ? NotFound() : Ok(subscription);
    }

    /// <summary>
    /// Gets the data points directly under the group <paramref name="id"/>.
    /// </summary>
    [HttpGet("{id}/points")]
    public async Task<ActionResult<List<DataPoint>>> GetPoints(int id)
    {
        var points = await _pointService.GetPointsByGroupAsync(id);
        return points == null ? NotFound() : Ok(points);
    }

    [Obsolete("Use GetGroupTree instead, API: GET api/point-groups/{id?}")]
    [HttpGet("{id}/subtree")]
    public async Task<ActionResult<List<PointGroup>>> GetSubtree(int id)
    {
        var nodes = await _groupService.GetNestedTreeAsync(id);
        return Ok(nodes);
    }

    /// <summary>
    /// Gets the nested tree starting from the group <paramref name="id"/>,
    /// or all trees (forest) when <paramref name="id"/> is omitted.
    /// </summary>
    [HttpGet("{id?}")]
    public async Task<ActionResult<List<PointGroup>>> GetGroupTree(int? id)
    {
        var nodes = await _groupService.GetNestedTreeAsync(id);
        return Ok(nodes);
    }
}
