using AutoClutch.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Query;

namespace AutoClutch.ODataApiController.Core;

public abstract class ODataCollectionController<TEntity, TKey>(IEntityReader<TEntity, TKey> reader,
    IODataQuerySource<TEntity> source) : ODataApiController<TEntity, TKey>(reader)
    where TEntity : class where TKey : notnull
{
    [HttpGet]
    [EnableQuery(PageSize = 100, MaxTop = 100, AllowedQueryOptions = AllowedQueryOptions.Select |
        AllowedQueryOptions.Filter | AllowedQueryOptions.OrderBy | AllowedQueryOptions.Skip | AllowedQueryOptions.Top)]
    public virtual IActionResult Get() => Ok(source.Query());
}
