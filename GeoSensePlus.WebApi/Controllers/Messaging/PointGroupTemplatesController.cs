using GeoSensePlus.Core.Services;
using GeoSensePlus.Data.DatabaseModels.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace GeoSensePlus.WebApi.Controllers.Messaging;

public record CreateTemplateRequest(string Name, string? Description = null, JsonDocument? Definition = null);
public record UpdateTemplateRequest(string? Name = null, string? Description = null, JsonDocument? Definition = null);

/// <summary>
/// Manages point group templates of the state directory service.
/// </summary>
[ApiController]
[Route("api/point-group-templates")]
public class PointGroupTemplatesController : ControllerBase
{
    private readonly IPointGroupTemplateService _service;
    ILogger<PointGroupTemplatesController> _logger;

    public PointGroupTemplatesController(ILogger<PointGroupTemplatesController> logger, IPointGroupTemplateService service)
    {
        _logger = logger;
        _service = service;
    }

    /// <summary>
    /// Creates a template. The definition is the root group node of the template tree
    /// (see <see cref="TemplateGroup"/>); it is validated and stored as jsonb.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<PointGroupTemplate>> CreateTemplate([FromBody] CreateTemplateRequest request)
    {
        try
        {
            var template = await _service.CreateTemplateAsync(request.Name, request.Description, request.Definition);
            return CreatedAtAction(nameof(GetTemplate), new { id = template.Id }, template);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)   // invalid template definition
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// Gets all templates, definitions included.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<List<PointGroupTemplate>>> GetTemplates()
    {
        return Ok(await _service.GetAllTemplatesAsync());
    }

    /// <summary>
    /// Gets a single template by its <paramref name="id"/>, definition included.
    /// </summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<PointGroupTemplate>> GetTemplate(int id)
    {
        var template = await _service.GetTemplateByIdAsync(id);
        return template == null ? NotFound() : Ok(template);
    }

    /// <summary>
    /// Updates the mutable attributes of a template: name, description and definition.
    /// Only provided (non-null) fields are updated.
    /// </summary>
    [HttpPut("{id}")]
    public async Task<ActionResult<PointGroupTemplate>> UpdateTemplate(int id, [FromBody] UpdateTemplateRequest request)
    {
        try
        {
            var template = await _service.UpdateTemplateAsync(id, request.Name, request.Description, request.Definition);
            return template == null ? NotFound() : Ok(template);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)   // invalid template definition
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// Deletes a template. Groups previously created by applying it are unaffected - they don't reference the template.
    /// </summary>
    [HttpDelete("{id}")]
    public async Task<IActionResult> RemoveTemplate(int id)
    {
        var result = await _service.RemoveTemplateAsync(id);
        return result ? Ok() : NotFound();
    }
}
