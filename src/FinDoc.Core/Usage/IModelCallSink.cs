using FinDoc.Core.Data;
using Microsoft.Extensions.DependencyInjection;

namespace FinDoc.Core.Usage;

/// <summary>Where the usage layer puts each <see cref="ModelCall"/>. The app saves them to Postgres; tests keep them in a list.</summary>
public interface IModelCallSink
{
    Task SaveAsync(ModelCall call, CancellationToken ct);
}

/// <summary>
/// Saves each call as a row of the ModelCalls table in Postgres. A singleton (the chat client that calls it is one), so it opens a
/// scope per save for a fresh DbContext: a DbContext is scoped and not thread-safe.
/// </summary>
public sealed class DbModelCallSink(IServiceScopeFactory scopes) : IModelCallSink
{
    public async Task SaveAsync(ModelCall call, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinDocDbContext>();
        db.ModelCalls.Add(call);
        await db.SaveChangesAsync(ct);
    }
}
