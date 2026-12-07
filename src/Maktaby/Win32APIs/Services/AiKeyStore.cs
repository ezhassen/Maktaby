using Maktaby.Core.Interfaces;
using Maktaby.Native;

namespace Maktaby.Win32.Services;

/// <summary>
/// Keeps the AI provider's API key in the Windows Credential Manager instead of UserSettings.json,
/// so it never lands in a settings file, a log or an exported layout.
/// </summary>
public sealed class AiKeyStore : IAiKeyStore
{
    private const string TargetName = "Maktaby/AI/ApiKey";

    public string? Read() => CredentialManager.Read(TargetName);

    public bool Write(string apiKey) => CredentialManager.Write(TargetName, apiKey);

    public bool Delete() => CredentialManager.Delete(TargetName);
}
