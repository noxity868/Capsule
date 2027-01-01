using System.Text.Json;
using System.Text.Json.Nodes;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>
/// v3.7.0: Exports and imports Capsule settings for moving to another PC.
/// Always excludes local private fields (printer IP/serial/access code, greeting name, VPN script path)
/// on export and preserves them untouched on import, keeping a timestamped backup of current settings.
/// </summary>
internal static class SettingsTransfer
{
    public static readonly string[] ExcludedPrivateFields =
    {
        nameof(Settings.BambuAccessCode),
        nameof(Settings.BambuSerial),
        nameof(Settings.BambuIp),
        nameof(Settings.GreetingName),
        nameof(Settings.VpnScriptPath),
        nameof(Settings.BirthdayDate),
    };

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void ExportToFile(Settings current, string destinationPath)
    {
        var node = JsonSerializer.SerializeToNode(current, Options)?.AsObject()
            ?? throw new InvalidOperationException("Failed to serialize settings");
        foreach (var priv in ExcludedPrivateFields)
            node.Remove(priv);

        var envelope = new JsonObject
        {
            ["format"] = "Capsule.Settings",
            ["version"] = "3.8.0",
            ["exportedAt"] = DateTime.UtcNow.ToString("O"),
            ["excludedPrivateFields"] = new JsonArray(ExcludedPrivateFields.Select(f => JsonValue.Create(f)).ToArray()),
            ["settings"] = node,
        };
        File.WriteAllText(destinationPath, envelope.ToJsonString(Options));
    }

    public static bool ImportFromFile(string sourcePath, Settings target, out string message)
    {
        bool en = Loc.Language == "en";
        try
        {
            if (!File.Exists(sourcePath))
            {
                message = global::DynamicIsland.Core.Loc.T("Missing");
                return false;
            }
            var raw = File.ReadAllText(sourcePath);
            var root = JsonNode.Parse(raw)?.AsObject();
            if (root is null)
            {
                message = global::DynamicIsland.Core.Loc.T("S_InvalidJSONFile_ce32e7ce73");
                return false;
            }

            JsonObject? payload = null;
            if (root["format"]?.GetValue<string>() is "Capsule.Settings" or "DynamicIsland.Settings" && root["settings"] is JsonObject sObj)
                payload = sObj;
            else if (root["Theme"] is not null || root["Language"] is not null)
                payload = root; // allow plain settings.json too, still stripping private fields

            if (payload is null)
            {
                message = global::DynamicIsland.Core.Loc.T("S_NotACapsuleSettings_d6dd0e4218");
                return false;
            }

            // Strip any private fields from incoming payload so local secrets are NEVER overwritten.
            foreach (var priv in ExcludedPrivateFields)
                payload.Remove(priv);

            var incoming = JsonSerializer.Deserialize<Settings>(payload.ToJsonString(), Options);
            if (incoming is null)
            {
                message = global::DynamicIsland.Core.Loc.T("S_CouldNotReadSettings_57c709720f");
                return false;
            }

            // Keep a timestamped backup of current settings before applying.
            string backupName = $"settings.backup-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            Storage.Save(backupName, target);

            // Preserve local private fields explicitly.
            string keepIp = target.BambuIp, keepSerial = target.BambuSerial, keepCode = target.BambuAccessCode;
            string keepName = target.GreetingName, keepVpn = target.VpnScriptPath, keepBday = target.BirthdayDate;

            foreach (var prop in typeof(Settings).GetProperties())
            {
                if (!prop.CanRead || !prop.CanWrite) continue;
                if (ExcludedPrivateFields.Contains(prop.Name)) continue;
                prop.SetValue(target, prop.GetValue(incoming));
            }

            target.BambuIp = keepIp;
            target.BambuSerial = keepSerial;
            target.BambuAccessCode = keepCode;
            target.GreetingName = keepName;
            target.VpnScriptPath = keepVpn;
            target.BirthdayDate = keepBday;

            Storage.Save("settings.json", target);
            message = global::DynamicIsland.Core.Loc.F("S_ImportedBackup_408f0a154c", backupName);
            return true;
        }
        catch (Exception ex)
        {
            Storage.Log(ex);
            message = global::DynamicIsland.Core.Loc.T("S_InvalidSettingsFile_d6c3ccdd90");
            return false;
        }
    }
}
