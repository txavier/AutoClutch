using AutoClutch.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Query;

namespace AutoClutch.ODataApiController.Core;

/// <summary>
/// A single OData controller exposing full CRUD: keyed GET and writes from
/// <see cref="ODataWriteController{TEntity, TKey}"/>, plus the collection query over
/// <see cref="IODataQuerySource{TEntity}"/>.
/// </summary>
public abstract class ODataCrudController<TEntity, TKey> : ODataWriteController<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    private readonly IODataQuerySource<TEntity> _source;

    protected ODataCrudController(
        IEntityReader<TEntity, TKey> reader,
        IODataQuerySource<TEntity> source,
        IErrorService? errorService = null)
        : base(reader, errorService)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    /// <summary>Returns the query source, letting OData apply the host's query options.</summary>
    [HttpGet]
    [EnableQuery(PageSize = 100, MaxTop = 100, AllowedQueryOptions = AllowedQueryOptions.Select |
        AllowedQueryOptions.Filter | AllowedQueryOptions.OrderBy | AllowedQueryOptions.Skip |
        AllowedQueryOptions.Top | AllowedQueryOptions.Count)]
    public virtual IActionResult Get() => Ok(_source.Query());
}
