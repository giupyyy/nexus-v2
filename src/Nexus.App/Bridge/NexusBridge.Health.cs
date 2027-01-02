using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private HealthCheckService? _healthCheckService;

    private HealthCheckService HealthCheck => _healthCheckService ??= new HealthCheckService(_db, _settings, _dataSafety, _tracking);

    private object HealthCheckAction() => HealthCheck.Build();

    private object HealthFixAction(JsonObject? p) => HealthCheck.Fix(GetString(p, "id"));

    private object BackupExportOffPcAction(JsonObject? p) => _dataSafety.ExportOffPcBackup(GetString(p, "folder"));

    private object BackupTestOffPcAction(JsonObject? p) => _dataSafety.TestOffPcBackup(GetString(p, "folder"));
}
