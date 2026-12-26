using AutoClutch.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AutoClutch.Controller.Core;

/// <summary>Provides a keyed lookup helper without registering inherited MVC actions.</summary>
public abstract class RepositoryController<TEntity, TKey> : ControllerBase
    where TEntity : class where TKey : notnull
{
    private readonly Func<TKey, CancellationToken, Task<TEntity?>> _find;

    public RepositoryController(IEntityReader<TEntity, TKey> reader) : this(reader.FindAsync)
    {
    }

    protected RepositoryController(Func<TKey, CancellationToken, Task<TEntity?>> find) => _find = find;

    protected async Task<ActionResult<TEntity>> GetByKeyAsync(TKey key, CancellationToken cancellationToken = default)
    {
        var entity = await _find(key, cancellationToken);
        if (entity is null)
        {
            return NotFound();
        }

        return Ok(entity);
    }
}

/// <summary>Provides CRUD actions for a concrete controller to expose under its own route and authorization policy.</summary>
[ApiController]
[Produces("application/json")]
public abstract class RepositoryController<TEntity, TService, TKey>(TService service)
    : RepositoryController<TEntity, TKey>(service.Get)
    where TEntity : class where TService : IEntityReader<TEntity, TKey> where TKey : notnull
{
    [HttpGet]
    public virtual async Task<ActionResult<IEnumerable<TEntity>>> List([FromQuery] TKey? parentId)
    {
        var context = HttpContext;
        var ct = context?.RequestAborted ?? default;
        // With a notnull generic key, TKey? does not wrap value types in Nullable<TKey>.
        // For HTTP calls, use presence of the bound query parameter, not the key's default value.
        var result = parentId is { } id && (context is null || context.Request.Query.ContainsKey(nameof(parentId)))
            ? await service.List(id, ct)
            : await service.List(ct);
        return result is null ? Problem(statusCode: StatusCodes.Status500InternalServerError) : Ok(result);
    }

    [HttpGet("{id}")]
    public virtual Task<ActionResult<TEntity>> Get([FromRoute] TKey id) =>
        GetByKeyAsync(id, HttpContext?.RequestAborted ?? default);

    [HttpPost]
    public virtual async Task<ActionResult> Create([FromBody] TEntity entity)
    {
        if (entity is null)
        {
            return BadRequest("An entity is required.");
        }

        PrepareForCreate(entity);
        var id = await service.AddWithKeyAsync(entity, HttpContext?.RequestAborted ?? default);
        return CreatedAtAction(nameof(Get), new { id }, entity);
    }

    [HttpPut("{id}")]
    public virtual async Task<IActionResult> Update([FromRoute] TKey id, [FromBody] TEntity entity,
        CancellationToken cancellationToken)
    {
        if (entity is null)
        {
            return BadRequest("An entity is required.");
        }

        if (!EqualityComparer<TKey>.Default.Equals(id, GetEntityKey(entity)))
        {
            return BadRequest("The route ID must match the entity ID.");
        }

        PrepareForUpdate(entity);
        var count = await service.UpdateWithCountAsync(id, entity, HttpContext?.User.Identity?.Name, cancellationToken);
        // A provider may report zero for a no-op update as well as for a missing row.
        if (count == 0 && await service.Get(id, cancellationToken) is null)
        {
            return NotFound();
        }

        return Ok(count);
    }

    [HttpDelete("{id}")]
    public virtual async Task<IActionResult> Delete([FromRoute] TKey id)
    {
        var ct = HttpContext?.RequestAborted ?? default;
        if (await service.DeleteAsync(id, ct))
        {
            return NoContent();
        }

        return await service.Get(id, ct) is null
            ? NotFound()
            : BadRequest("The entity could not be deleted.");
    }

    protected abstract TKey GetEntityKey(TEntity entity);

    /// <summary>Allows the host to stamp a new entity before it is saved.</summary>
    protected virtual void PrepareForCreate(TEntity entity) { }

    /// <summary>Allows the host to stamp an existing entity without changing its validated key.</summary>
    protected virtual void PrepareForUpdate(TEntity entity) { }
}
