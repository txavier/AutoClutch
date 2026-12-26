namespace AutoClutch.ODataApiController.Core;

/// <summary>Optional collection query support for OData, separate from the repository contract.</summary>
public interface IODataQuerySource<out TEntity> where TEntity : class
{
    /// <summary>Returns a query restricted to entities the current request is authorized to read.</summary>
    IQueryable<TEntity> Query();
}
