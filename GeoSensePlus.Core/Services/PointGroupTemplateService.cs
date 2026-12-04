using GeoSensePlus.Data.DatabaseModels.Messaging;
using GeoSensePlus.Data.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace GeoSensePlus.Core.Services;

/// <summary>
/// Manages point group templates. The templates maintained here are applied by
/// <see cref="IPointGroupService.ApplyTemplateAsync"/>, which materializes a template's root node
/// (with all its child groups and data points) as child group(s) under a parent group.
/// </summary>
public interface IPointGroupTemplateService
{
    /// <summary>
    /// Creates a template. The definition must be a valid template tree, which is checked by parsing it.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown if name is empty or definition is missing</exception>
    /// <exception cref="InvalidOperationException">Thrown if the definition is not a valid template tree</exception>
    Task<PointGroupTemplate> CreateTemplateAsync(string name, string? description = null, JsonDocument? definition = null);
    Task<List<PointGroupTemplate>> GetAllTemplatesAsync();
    Task<PointGroupTemplate?> GetTemplateByIdAsync(int id);
    Task<bool> RemoveTemplateAsync(int id);
    /// <summary>
    /// Updates the mutable attributes of a template: name, description and definition.
    /// Only provided (non-null) values are applied.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown if name is provided but empty</exception>
    /// <exception cref="InvalidOperationException">Thrown if a provided definition is not a valid template tree</exception>
    Task<PointGroupTemplate?> UpdateTemplateAsync(int id, string? name = null, string? description = null, JsonDocument? definition = null);
}

public class PointGroupTemplateService : IPointGroupTemplateService
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<PointGroupTemplateService> _logger;

    public PointGroupTemplateService(ApplicationDbContext context, ILogger<PointGroupTemplateService> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc cref="IPointGroupTemplateService.CreateTemplateAsync"/>
    public async Task<PointGroupTemplate> CreateTemplateAsync(string name, string? description = null, JsonDocument? definition = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Template name is required", nameof(name));

        if (definition == null)
            throw new ArgumentException("Template definition is required", nameof(definition));

        TemplateGroup.Parse(definition);    // reject invalid definitions before they are stored

        var template = new PointGroupTemplate { Name = name, Description = description ?? string.Empty, Definition = definition };
        _context.Set<PointGroupTemplate>().Add(template);
        await _context.SaveChangesAsync();
        return template;
    }

    public async Task<List<PointGroupTemplate>> GetAllTemplatesAsync()
    {
        return await _context.Set<PointGroupTemplate>().ToListAsync();
    }

    public async Task<PointGroupTemplate?> GetTemplateByIdAsync(int id)
    {
        return await _context.Set<PointGroupTemplate>().FindAsync(id);
    }

    /// <inheritdoc cref="IPointGroupTemplateService.RemoveTemplateAsync"/>
    public async Task<bool> RemoveTemplateAsync(int id)
    {
        var template = await _context.Set<PointGroupTemplate>().FindAsync(id);
        if (template == null)
            return false;

        _context.Set<PointGroupTemplate>().Remove(template);
        await _context.SaveChangesAsync();
        return true;
    }

    /// <inheritdoc cref="IPointGroupTemplateService.UpdateTemplateAsync"/>
    public async Task<PointGroupTemplate?> UpdateTemplateAsync(int id, string? name = null, string? description = null, JsonDocument? definition = null)
    {
        var template = await _context.Set<PointGroupTemplate>().FindAsync(id);
        if (template == null)
            return null;

        if (name != null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Template name cannot be empty", nameof(name));
            template.Name = name;
        }

        if (description != null)
            template.Description = description;

        if (definition != null)
        {
            TemplateGroup.Parse(definition);    // reject invalid definitions before they are stored
            template.Definition = definition;
        }

        await _context.SaveChangesAsync();
        return template;
    }
}
