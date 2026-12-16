using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace CFRezManager;

internal static class BlenderBridge
{
    internal static string CreateOutputPath()
    {
        string temp = Directory.Exists(@"D:\.Temp") ? @"D:\.Temp" : Path.GetTempPath();
        string folder = Path.Combine(temp, "CFRezManager", "Blender", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, "selection.obj");
    }

    internal static void Send(LithTechObjExportResult result, string? executable)
    {
        string script = Path.Combine(AppContext.BaseDirectory, "Blender", "cf_rez_import.py");
        if (executable is not null && !File.Exists(script))
            throw new FileNotFoundException(script);

        string directory = Path.GetDirectoryName(UserSettings.SettingsPath)!;
        Directory.CreateDirectory(directory);
        string latest = Path.Combine(directory, "blender-selection.json");
        string staging = latest + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(new { path = result.ObjPath, missing = result.MissingTextureCount }));
            File.Move(staging, latest, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }

        if (executable is null) return;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (string arg in new[] { "--factory-startup", "--python", script, "--", "--cf-rez-import", result.ObjPath })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
    }
}
