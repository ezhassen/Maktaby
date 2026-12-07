namespace Maktaby.Core.Interfaces;

/// <summary>Stores the AI provider's API key outside the app's JSON settings.</summary>
public interface IAiKeyStore
{
    string? Read();

    bool Write(string apiKey);

    bool Delete();
}
