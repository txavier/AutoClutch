using AutoClutch.Core;
using AutoClutch.Repo.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Deltas;
using Microsoft.AspNetCore.OData.Formatter;
using Microsoft.OData;

namespace AutoClutch.ODataApiController.Core;

/// <summary>
/// Adds OData write actions (POST, PUT, PATCH, DELETE) over an
/// <see cref="IEntityReader{TEntity, TKey}"/>.
/// </summary>
/// <remarks>
/// <para>
/// A reader that supports only lookups leaves the write members at their default
/// <see cref="NotSupportedException"/> implementations. The engine catches that and answers 405
/// rather than exposing an unhandled failure. Other failures are recorded on
/// <see cref="ErrorService"/> and answered as OData errors; provider exception text is never sent
/// to the caller.
/// </para>
/// <para>
/// Hosts keep authorization, DTO mapping, and audit logging. Override
/// <see cref="PrepareForCreate"/> and <see cref="PrepareForUpdate"/> to stamp entities before they
/// are saved. Unlike the .NET Framework controller, this base does not carry soft-delete handling
/// because the modern repository contract has no soft-delete operation.
/// </para>
/// </remarks>
public abstract class ODataWriteController<TEntity, TKey> : ODataApiController<TEntity, TKey>
    where TEntity : class where TKey : notnull
{
    private readonly IEntityReader<TEntity, TKey> _reader;
    private readonly IErrorService _errorService;

    protected ODataWriteController(IEntityReader<TEntity, TKey> reader, IErrorService? errorService = null)
        : base(reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
        _errorService = errorService ?? new ErrorService();
    }

    /// <summary>Where this controller records write failures and provider error details.</summary>
    public IErrorService ErrorService => _errorService;

    /// <summary>Creates an entity with POST and returns 201 with the stored entity.</summary>
    [HttpPost]
    public virtual async Task<IActionResult> Post([FromBody] TEntity entity, CancellationToken cancellationToken)
    {
        if (entity is null)
        {
            return BadRequest("An entity is required.");
        }

        PrepareForCreate(entity);
        return await ExecuteWriteAsync(
            async () =>
            {
                var added = await _reader.AddAsync(entity, cancellationToken).ConfigureAwait(false);
                return Created(added);
            }).ConfigureAwait(false);
    }

    /// <summary>Replaces an entity with PUT. Returns 404 when the key does not exist.</summary>
    [HttpPut]
    public virtual async Task<IActionResult> Put(
        [FromODataUri] TKey key,
        [FromBody] TEntity update,
        CancellationToken cancellationToken)
    {
        if (update is null)
        {
            return BadRequest("An entity is required.");
        }

        PrepareForUpdate(update);
        return await ExecuteWriteAsync(
            async () =>
            {
                if (await _reader.UpdateAsync(key, update, cancellationToken).ConfigureAwait(false))
                {
                    return Updated(update);
                }

                if (await _reader.FindAsync(key, cancellationToken).ConfigureAwait(false) is null)
                {
                    return NotFound();
                }

                _errorService.AddError($"The entity with key '{key}' could not be updated.");
                return BadRequest("The entity could not be updated.");
            }).ConfigureAwait(false);
    }

    /// <summary>Partially updates an entity with PATCH by applying an OData delta to the stored entity.</summary>
    [HttpPatch]
    public virtual async Task<IActionResult> Patch(
        [FromODataUri] TKey key,
        [FromBody] Delta<TEntity> delta,
        CancellationToken cancellationToken)
    {
        if (delta is null)
        {
            return BadRequest("A delta payload is required.");
        }

        return await ExecuteWriteAsync(
            async () =>
            {
                var entity = await _reader.FindAsync(key, cancellationToken).ConfigureAwait(false);
                if (entity is null)
                {
                    return NotFound();
                }

                delta.Patch(entity);
                PrepareForUpdate(entity);
                if (!await _reader.UpdateAsync(key, entity, cancellationToken).ConfigureAwait(false))
                {
                    _errorService.AddError($"The entity with key '{key}' could not be updated.");
                    return BadRequest("The entity could not be updated.");
                }

                return Updated(entity);
            }).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes an entity, or soft-deletes it when <paramref name="softDelete"/> is true. Returns 204
    /// on success, 404 when the key does not exist, and 405 when soft delete is unsupported.
    /// </summary>
    [HttpDelete]
    public virtual async Task<IActionResult> Delete([FromODataUri] TKey key, CancellationToken cancellationToken,
        [FromQuery] bool softDelete = false)
    {
        return await ExecuteWriteAsync(
            async () =>
            {
                if (softDelete)
                {
                    if (_reader is not ISoftDeleteRepository<TEntity, TKey> softDeletable)
                    {
                        throw new NotSupportedException("The repository does not support soft deletes.");
                    }
                    return await softDeletable.SoftDeleteAsync(key, auditData: null, cancellationToken).ConfigureAwait(false)
                        ? NoContent()
                        : NotFound();
                }

                if (await _reader.DeleteAsync(key, cancellationToken).ConfigureAwait(false))
                {
                    return NoContent();
                }

                if (await _reader.FindAsync(key, cancellationToken).ConfigureAwait(false) is null)
                {
                    return NotFound();
                }

                _errorService.AddError($"The entity with key '{key}' could not be deleted.");
                return BadRequest("The entity could not be deleted.");
            }).ConfigureAwait(false);
    }

    /// <summary>Allows the host to stamp a new entity before it is saved.</summary>
    protected virtual void PrepareForCreate(TEntity entity)
    {
    }

    /// <summary>Allows the host to stamp an entity before an update is saved.</summary>
    protected virtual void PrepareForUpdate(TEntity entity)
    {
    }

    private async Task<IActionResult> ExecuteWriteAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NotSupportedException exception)
        {
            _errorService.AddError(exception.Message);
            return StatusCode(
                StatusCodes.Status405MethodNotAllowed,
                new ODataError
                {
                    Code = "NotSupported",
                    Message = "The repository does not support this write operation.",
                });
        }
        catch (Exception exception)
        {
            _errorService.AddError(exception.Message);
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                new ODataError
                {
                    Code = "WriteFailed",
                    Message = "The OData write operation failed.",
                });
        }
    }
}
