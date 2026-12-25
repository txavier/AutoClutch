using AutoClutch.Core;
using Microsoft.AspNetCore.Mvc;

namespace AutoClutch.Controller.Core;

public abstract class RepositoryController<TEntity, TKey>(IEntityReader<TEntity, TKey> reader) : ControllerBase
    where TEntity : class where TKey : notnull
{
    protected async Task<ActionResult<TEntity>> GetByKeyAsync(TKey key, CancellationToken cancellationToken = default)
    {
        var entity = await reader.FindAsync(key, cancellationToken);
        if (entity is null)
        {
            return NotFound();
        }

        return Ok(entity);
    }
}
