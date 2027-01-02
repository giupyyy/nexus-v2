using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private readonly object _archiveGuardGate = new();
    private ArchiveGuardService? _archiveGuard;

    private ArchiveGuardService ArchiveGuard
    {
        get
        {
            lock (_archiveGuardGate)
            {
                return _archiveGuard ??= new ArchiveGuardService(_db, _settings);
            }
        }
    }

    private object ArchiveGuardCheckAction() => ArchiveGuard.Check();
}
