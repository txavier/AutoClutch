using AutoClutch.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Formatter;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;

namespace AutoClutch.ODataApiController.Core;

public abstract class ODataApiController<TEntity, TKey>(IEntityReader<TEntity, TKey> reader) : ODataController
    where TEntity : class where TKey : notnull
{
    [HttpGet]
    [EnableQuery(AllowedQueryOptions = AllowedQueryOptions.Select)]
    public virtual async Task<IActionResult> Get([FromODataUri] TKey key, CancellationToken cancellationToken)
    {
        var entity = await reader.FindAsync(key, cancellationToken);
        if (entity is null)
        {
            return NotFound();
        }

        return Ok(entity);
    }
}
