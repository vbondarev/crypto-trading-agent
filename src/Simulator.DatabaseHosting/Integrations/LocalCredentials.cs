using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Simulator.DatabaseHosting.Integrations;

[SupportedOSPlatform("windows")]
internal static class LocalCredentials
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    internal static async Task<RoleProjection> ReadAsync(PostgresOptions options, CancellationToken token)
    {
        var directory = new DirectoryInfo(Path.Combine(Environment.CurrentDirectory, "src", "Simulator.Hosting"));
        var file = new FileInfo(Path.Combine(directory.FullName, "appsettings.secrets.json"));
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidDataException();
        if (new DriveInfo(directory.Root.FullName).DriveType != DriveType.Fixed ||
            File.Exists(Path.Combine(Environment.CurrentDirectory, ".env.local")))
        {
            throw new InvalidDataException();
        }
        for (var parent = directory; parent != null; parent = parent.Parent)
        {
            EnsureLocal(parent);
        }
        CheckSync(directory.FullName);
        CheckAccess(directory.GetAccessControl(), owner);
        EnsureLocal(file);
        CheckAccess(file.GetAccessControl(), owner);
        await using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        var final = new StringBuilder(32768);
        var length = GetFinalPathNameByHandle(input.SafeFileHandle, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity ||
            !string.Equals(final.ToString(), @"\\?\" + file.FullName, StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandle(input.SafeFileHandle, out var info) || info.Links != 1 || input.Length > 16384)
        {
            throw new InvalidDataException();
        }
        CheckAccess(input.GetAccessControl(), owner);
        return await BindAsync(input, options, token);
    }

    private static void CheckSync(string directory)
    {
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial", "PUBLIC" })
        {
            Reject(Environment.GetEnvironmentVariable(name));
        }
        using var providers = Registry.CurrentUser.OpenSubKey(@"Software\SyncEngines\Providers");
        if (providers != null)
        {
            Visit(providers);
        }

        void Visit(RegistryKey key)
        {
            Reject(key.GetValue("MountPoint") as string);
            foreach (var name in key.GetSubKeyNames())
            {
                using var subkey = key.OpenSubKey(name) ?? throw new InvalidDataException();
                Visit(subkey);
            }
        }

        void Reject(string? path)
        {
            if (!string.IsNullOrEmpty(path) && (directory + "\\").StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException();
            }
        }
    }

    private static void EnsureLocal(FileSystemInfo entry)
    {
        if (!entry.Exists || (entry.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0 ||
            entry.Name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ||
            entry.Name.ToUpperInvariant() is "DROPBOX" or "GOOGLE DRIVE" or "ICLOUDDRIVE" or "WWWROOT" or "PUBLIC" or "BIN" or "OBJ" or "ARTIFACTS")
        {
            throw new InvalidDataException();
        }
    }

    private static void CheckAccess(FileSystemSecurity security, SecurityIdentifier owner)
    {
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
        if (security.GetOwner(typeof(SecurityIdentifier)) != owner || rules.Count != 1 ||
            rules[0] is not FileSystemAccessRule { AccessControlType: AccessControlType.Allow, FileSystemRights: FileSystemRights.FullControl } rule ||
            rule.IdentityReference != owner)
        {
            throw new InvalidDataException();
        }
    }

    private static async Task<RoleProjection> BindAsync(Stream input, PostgresOptions options, CancellationToken token)
    {
        using var document = await JsonDocument.ParseAsync(input, new() { MaxDepth = 3 }, token);
        var root = document.RootElement;
        foreach (var item in root.EnumerateObject())
        {
            if (item.Name is "Application" or "Migrations")
            {
                foreach (var field in item.Value.EnumerateObject())
                {
                    if (field.Name is not ("Username" or "Password") || !Valid(field.Value.GetString()))
                    {
                        throw new InvalidDataException();
                    }
                }
            }
            else if (item.Name is not ("Bls" or "Fred") || !Valid(item.Value.GetString()))
            {
                throw new InvalidDataException();
            }
        }
        input.Position = 0;
        using var source = new ConfigurationManager();
        source.AddJsonStream(input);
        var app = source.GetRequiredSection("Application");
        var owner = source.GetRequiredSection("Migrations");
        foreach (var pair in new[] { app, owner })
        {
            if (!Valid(pair["Username"]) || !Valid(pair["Password"]) || Encoding.UTF8.GetByteCount(pair["Username"]!) > 63)
            {
                throw new InvalidDataException();
            }
        }
        if (app["Username"] == owner["Username"] || app["Password"] == owner["Password"])
        {
            throw new InvalidDataException();
        }
        var services = new ServiceCollection();
        services.AddOptions<RoleProjection>().Bind(source.GetRequiredSection(options.Role))
            .Configure(o =>
            {
                if (options.Web)
                {
                    o.Bls = source["Bls"];
                    o.Fred = source["Fred"];
                }
            });
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<RoleProjection>>().Value;

        static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Contains('\0');
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileInformation
    {
        [FieldOffset(40)]
        internal uint Links;
    }
}
