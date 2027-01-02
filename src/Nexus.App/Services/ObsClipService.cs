using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

/// <summary>OBS WebSocket connection settings. The password is only kept in memory after DPAPI decryption.</summary>
public sealed class ObsConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 4455;
    public bool Enabled { get; set; }
    public string Password { get; set; } = string.Empty;
    public bool HasPassword => !string.IsNullOrEmpty(Password);
}

/// <summary>Safe status for the Clips page. This never includes the OBS password.</summary>
public sealed class ObsStatusInfo
{
    public bool Enabled { get; set; }
    public bool Configured { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 4455;
    public bool HasPassword { get; set; }
    public bool Connected { get; set; }
    public string Version { get; set; } = string.Empty;
    public bool ReplayBufferActive { get; set; }
    public string Message { get; set; } = string.Empty;
}

/// <summary>Result of an OBS connection test or replay buffer save.</summary>
public sealed class ObsActionResult
{
    public bool Ok { get; set; }
    public bool Connected { get; set; }
    public string Version { get; set; } = string.Empty;
    public bool ReplayBufferActive { get; set; }
    public string SavedReplayPath { get; set; } = string.Empty;
    public int IndexedClips { get; set; }
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Optional local OBS Studio WebSocket v5 integration. Saves the OBS Replay Buffer and then lets
/// the clip library index the new file. No screen capture happens inside NEXUS.
/// </summary>
public sealed class ObsClipService
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 4455;

    public const string HostKey = "obs_ws_host";
    public const string PortKey = "obs_ws_port";
    public const string EnabledKey = "obs_ws_enabled";
    public const string PasswordKey = "obs_ws_password_enc";

    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(8);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly DatabaseService _db;

    public ObsClipService(DatabaseService db)
    {
        _db = db;
    }

    public ObsConfig LoadConfig()
    {
        var host = (_db.GetSetting(HostKey) ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(host)) host = DefaultHost;
        var portText = (_db.GetSetting(PortKey) ?? string.Empty).Trim();
        var port = int.TryParse(portText, out var parsed) && parsed >= 1 && parsed <= 65535 ? parsed : DefaultPort;
        var enabledText = (_db.GetSetting(EnabledKey) ?? string.Empty).Trim();
        var enabled = enabledText == "1" || string.Equals(enabledText, "true", StringComparison.OrdinalIgnoreCase);
        var password = SecretProtector.Unprotect(_db.GetSetting(PasswordKey) ?? string.Empty);
        return new ObsConfig
        {
            Host = host,
            Port = port,
            Enabled = enabled,
            Password = password
        };
    }

    public ObsStatusInfo GetStatus()
    {
        var cfg = LoadConfig();
        var savedHost = (_db.GetSetting(HostKey) ?? string.Empty).Trim();
        return new ObsStatusInfo
        {
            Enabled = cfg.Enabled,
            Configured = !string.IsNullOrWhiteSpace(savedHost) || cfg.Enabled || cfg.HasPassword,
            Host = cfg.Host,
            Port = cfg.Port,
            HasPassword = cfg.HasPassword,
            Connected = false,
            Message = cfg.Enabled
                ? "OBS clip saving is on. Use Test Connection to check OBS."
                : "OBS clip saving is off."
        };
    }

    /// <summary>Saves settings. A null field keeps its saved value; an empty password keeps the saved password unless clearPassword is true.</summary>
    public ObsStatusInfo SaveConfig(bool? enabled, string? host, int? port, string? password, bool clearPassword)
    {
        var current = LoadConfig();
        var nextHost = host == null ? current.Host : NormalizeHost(host);
        var nextPort = port ?? current.Port;
        if (nextPort < 1 || nextPort > 65535)
            throw new InvalidOperationException("OBS WebSocket port must be between 1 and 65535.");
        var nextEnabled = enabled ?? current.Enabled;

        _db.SetSetting(HostKey, nextHost);
        _db.SetSetting(PortKey, nextPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _db.SetSetting(EnabledKey, nextEnabled ? "1" : "0");

        if (clearPassword)
        {
            _db.DeleteSetting(PasswordKey);
        }
        else if (!string.IsNullOrWhiteSpace(password))
        {
            var protectedValue = SecretProtector.Protect(password);
            if (string.IsNullOrWhiteSpace(protectedValue))
                throw new InvalidOperationException("Windows could not protect the OBS password. Try again.");
            _db.SetSetting(PasswordKey, protectedValue);
        }

        return GetStatus();
    }

    public static string NormalizeHost(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) value = value[5..];
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        if (value.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use a local OBS host such as 127.0.0.1, not a secure web address.");
        value = value.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("OBS host is required. Use 127.0.0.1 for OBS on this PC.");
        if (value.Any(char.IsWhiteSpace) || value.Contains('/') || value.Contains('\\'))
            throw new InvalidOperationException("OBS host must be a host name or IP address, for example 127.0.0.1.");
        return value;
    }

    /// <summary>OBS WebSocket v5 authentication string: base64(sha256(base64(sha256(password + salt)) + challenge)).</summary>
    public static string BuildAuthString(string password, string salt, string challenge)
    {
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes((password ?? string.Empty) + (salt ?? string.Empty))));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + (challenge ?? string.Empty))));
    }

    /// <summary>Builds the OBS WebSocket v5 Identify message (op 1).</summary>
    public static string BuildIdentifyPayload(string? password, string? challenge, string? salt, int rpcVersion = 1)
    {
        var data = new JsonObject { ["rpcVersion"] = rpcVersion };
        if (!string.IsNullOrEmpty(salt) && !string.IsNullOrEmpty(challenge))
            data["authentication"] = BuildAuthString(password ?? string.Empty, salt, challenge);
        return new JsonObject { ["op"] = 1, ["d"] = data }.ToJsonString();
    }

    /// <summary>Builds an OBS WebSocket v5 request message (op 6).</summary>
    public static string BuildRequestJson(string requestType, string requestId, object? requestData = null)
    {
        var d = new JsonObject
        {
            ["requestType"] = requestType,
            ["requestId"] = requestId
        };
        if (requestData != null)
        {
            d["requestData"] = requestData is JsonNode node
                ? node.DeepClone()
                : JsonSerializer.SerializeToNode(requestData, JsonOpts);
        }
        return new JsonObject { ["op"] = 6, ["d"] = d }.ToJsonString();
    }

    public ObsActionResult TestConnection()
    {
        return TestConnectionAsync(LoadConfig()).GetAwaiter().GetResult();
    }

    public ObsActionResult SaveReplayBuffer()
    {
        var cfg = LoadConfig();
        if (!cfg.Enabled)
            return Fail("OBS clip saving is off. Turn it on in OBS settings on the Clips page first.");
        return SaveReplayBufferAsync(cfg).GetAwaiter().GetResult();
    }

    private static ObsActionResult Fail(string message) => new() { Ok = false, Message = message };

    private async Task<ObsActionResult> TestConnectionAsync(ObsConfig cfg)
    {
        using var cts = new CancellationTokenSource(OperationTimeout);
        ClientWebSocket? ws = null;
        try
        {
            ws = new ClientWebSocket();
            await ConnectAndIdentifyAsync(ws, cfg, cts.Token);
            var version = await GetVersionAsync(ws, cts.Token);
            var replayBufferActive = false;
            string bufferNote;
            try
            {
                var data = await SendRequestAsync(ws, "GetReplayBufferStatus", cts.Token);
                replayBufferActive = GetBool(data, "outputActive") ?? false;
                bufferNote = replayBufferActive
                    ? "Replay Buffer is active."
                    : "Replay Buffer is not active yet.";
            }
            catch (ObsRequestException ex)
            {
                bufferNote = "Replay Buffer is not available: " + ex.Message;
            }

            return new ObsActionResult
            {
                Ok = true,
                Connected = true,
                Version = version,
                ReplayBufferActive = replayBufferActive,
                Message = $"Connected to OBS {version}. {bufferNote}"
            };
        }
        catch (Exception ex)
        {
            return Fail(DescribeFailure(ex, cfg, ws));
        }
        finally
        {
            try { ws?.Dispose(); } catch { }
        }
    }

    private async Task<ObsActionResult> SaveReplayBufferAsync(ObsConfig cfg)
    {
        using var cts = new CancellationTokenSource(OperationTimeout);
        ClientWebSocket? ws = null;
        try
        {
            ws = new ClientWebSocket();
            await ConnectAndIdentifyAsync(ws, cfg, cts.Token);
            var version = await GetVersionAsync(ws, cts.Token);

            bool replayActive;
            try
            {
                var status = await SendRequestAsync(ws, "GetReplayBufferStatus", cts.Token);
                replayActive = GetBool(status, "outputActive") ?? false;
            }
            catch (ObsRequestException ex)
            {
                return Fail("OBS Replay Buffer is not available. Enable Replay Buffer in OBS Output settings first. " + ex.Message);
            }
            if (!replayActive)
                return Fail("OBS Replay Buffer is not active. Turn on Replay Buffer in OBS first.");

            try
            {
                await SendRequestAsync(ws, "SaveReplayBuffer", cts.Token);
            }
            catch (ObsRequestException ex)
            {
                return Fail("OBS could not save the replay clip: " + ex.Message);
            }

            string savedPath = string.Empty;
            try
            {
                await Task.Delay(400, cts.Token);
                var last = await SendRequestAsync(ws, "GetLastReplayBufferReplay", cts.Token);
                savedPath = GetString(last, "savedReplayPath") ?? string.Empty;
            }
            catch
            {
                // Saving already succeeded; the last file path is only a nice extra.
            }

            var message = string.IsNullOrWhiteSpace(savedPath)
                ? "OBS saved a replay clip."
                : $"OBS saved a replay clip: {savedPath}";
            return new ObsActionResult
            {
                Ok = true,
                Connected = true,
                Version = version,
                ReplayBufferActive = true,
                SavedReplayPath = savedPath,
                Message = message
            };
        }
        catch (Exception ex)
        {
            return Fail(DescribeFailure(ex, cfg, ws));
        }
        finally
        {
            try { ws?.Dispose(); } catch { }
        }
    }

    private static async Task ConnectAndIdentifyAsync(ClientWebSocket ws, ObsConfig cfg, CancellationToken ct)
    {
        var uri = new Uri($"ws://{cfg.Host}:{cfg.Port}");
        await ws.ConnectAsync(uri, ct);

        using var hello = await ReceiveJsonAsync(ws, ct);
        var root = hello.RootElement;
        if (!root.TryGetProperty("op", out var opEl) || !opEl.TryGetInt32(out var op) || op != 0)
            throw new InvalidOperationException("OBS sent an unexpected message. Check the WebSocket host and port.");
        if (!root.TryGetProperty("d", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("OBS sent an invalid hello message.");

        string? challenge = null;
        string? salt = null;
        if (data.TryGetProperty("authentication", out var authEl) && authEl.ValueKind == JsonValueKind.Object)
        {
            if (authEl.TryGetProperty("challenge", out var challengeEl)) challenge = challengeEl.GetString();
            if (authEl.TryGetProperty("salt", out var saltEl)) salt = saltEl.GetString();
        }

        if (!string.IsNullOrEmpty(salt) && !string.IsNullOrEmpty(challenge) && string.IsNullOrEmpty(cfg.Password))
            throw new InvalidOperationException("OBS requires a WebSocket password. Enter the password from OBS Tools > WebSocket Server Settings.");

        await SendTextAsync(ws, BuildIdentifyPayload(cfg.Password, challenge, salt), ct);
        using var identified = await ReceiveJsonAsync(ws, ct);
        var identifiedRoot = identified.RootElement;
        if (!identifiedRoot.TryGetProperty("op", out var iopEl) || !iopEl.TryGetInt32(out var iop) || iop != 2)
            throw new InvalidOperationException("OBS rejected the connection. Check the WebSocket password.");
    }

    private static async Task<string> GetVersionAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var data = await SendRequestAsync(ws, "GetVersion", ct);
        return GetString(data, "obsVersion") ?? "unknown version";
    }

    private static async Task<JsonElement?> SendRequestAsync(ClientWebSocket ws, string requestType, CancellationToken ct)
    {
        var requestId = "nexus-" + Guid.NewGuid().ToString("N");
        await SendTextAsync(ws, BuildRequestJson(requestType, requestId), ct);
        for (var i = 0; i < 100; i++)
        {
            using var doc = await ReceiveJsonAsync(ws, ct);
            var root = doc.RootElement;
            if (!root.TryGetProperty("op", out var opEl) || !opEl.TryGetInt32(out var op) || op != 7) continue;
            if (!root.TryGetProperty("d", out var d) || d.ValueKind != JsonValueKind.Object) continue;
            var responseId = GetString(d, "requestId");
            if (!string.Equals(responseId, requestId, StringComparison.Ordinal)) continue;

            if (d.TryGetProperty("requestStatus", out var statusEl) && statusEl.ValueKind == JsonValueKind.Object)
            {
                var ok = false;
                if (statusEl.TryGetProperty("result", out var resultEl) && resultEl.ValueKind == JsonValueKind.True) ok = true;
                if (!ok)
                {
                    var comment = GetString(statusEl, "comment") ?? "OBS rejected the request.";
                    var code = statusEl.TryGetProperty("code", out var codeEl) && codeEl.TryGetInt32(out var codeValue) ? codeValue : 0;
                    throw new ObsRequestException(code, comment);
                }
            }

            if (d.TryGetProperty("responseData", out var responseData) && responseData.ValueKind == JsonValueKind.Object)
                return responseData.Clone();
            return null;
        }
        throw new InvalidOperationException("OBS did not send an answer for " + requestType + ".");
    }

    private static async Task SendTextAsync(ClientWebSocket ws, string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<JsonDocument> ReceiveJsonAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                var code = ws.CloseStatus.HasValue ? (int)ws.CloseStatus.Value : 0;
                var description = string.IsNullOrWhiteSpace(ws.CloseStatusDescription) ? string.Empty : " " + ws.CloseStatusDescription;
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, $"OBS closed the connection ({code}).{description}");
            }
            if (result.MessageType == WebSocketMessageType.Text && result.Count > 0)
            {
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > 4 * 1024 * 1024)
                    throw new InvalidOperationException("OBS sent a message that is too large.");
            }
            if (!result.EndOfMessage) continue;
            if (ms.Length > 0) break;
        }
        ms.Position = 0;
        try
        {
            return await JsonDocument.ParseAsync(ms, cancellationToken: ct);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("OBS sent an unreadable message.");
        }
    }

    private static string? GetString(JsonElement? element, string name)
    {
        if (!element.HasValue || element.Value.ValueKind != JsonValueKind.Object) return null;
        if (!element.Value.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static bool? GetBool(JsonElement? element, string name)
    {
        if (!element.HasValue || element.Value.ValueKind != JsonValueKind.Object) return null;
        if (!element.Value.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.True) return true;
        if (value.ValueKind == JsonValueKind.False) return false;
        return null;
    }

    private static string DescribeFailure(Exception ex, ObsConfig cfg, ClientWebSocket? ws)
    {
        if (ex is OperationCanceledException)
            return $"OBS did not answer at {cfg.Host}:{cfg.Port} within {(int)OperationTimeout.TotalSeconds} seconds. Make sure OBS Studio is open and its WebSocket server is enabled.";
        if (ex is WebSocketException wse)
        {
            var closeStatus = ws?.CloseStatus;
            var closeCode = closeStatus.HasValue ? (int)closeStatus.Value : 0;
            var text = wse.Message ?? string.Empty;
            if (closeCode == 4009 || text.Contains("4009", StringComparison.Ordinal))
                return "OBS rejected the WebSocket password. Check Tools > WebSocket Server Settings in OBS.";
            if (closeCode == 4008 || text.Contains("4008", StringComparison.Ordinal))
                return "OBS is already connected to another WebSocket client. Close the other client and try again.";
            return $"Could not connect to OBS at {cfg.Host}:{cfg.Port}. Make sure OBS Studio is open and Tools > WebSocket Server Settings > Enable WebSocket server is on. {text}".Trim();
        }
        if (ex is InvalidOperationException)
            return ex.Message;
        return $"Could not connect to OBS at {cfg.Host}:{cfg.Port}. Make sure OBS Studio is open and its WebSocket server is enabled. {ex.Message}";
    }

    private sealed class ObsRequestException : Exception
    {
        public int Code { get; }
        public ObsRequestException(int code, string message) : base(message)
        {
            Code = code;
        }
    }
}
