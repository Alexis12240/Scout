namespace Scout.Core;

// Keep the original IOException/InvalidOperationException families for callers,
// while distinguishing an optimistic revision/checkpoint conflict from disk failure.
internal sealed class DerivedPublicationChangedException(string message):IOException(message);
internal sealed class DerivedCheckpointChangedException(string message):InvalidOperationException(message);
internal static class DerivedPersistenceHealth
{
    internal static void Run(CoordinatorHealthSupervisor health,ScoutComponent component,Action publish)
    {
        using var observation=health.Begin(component);
        try{publish();observation.Succeed();}
        catch(Exception error)when(error is SemanticSourceChangedException or DerivedPublicationChangedException or DerivedCheckpointChangedException)
        {observation.Defer();throw;}
        catch(Exception error){observation.Fail(error);throw;}
    }
}
