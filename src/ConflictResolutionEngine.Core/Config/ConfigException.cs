namespace ConflictResolutionEngine.Core.Config;

/// <summary>
/// Raised when configuration cannot be read or a value has the wrong type or an invalid value.
/// <see cref="Code"/> is <c>"config"</c>; <see cref="JsonPath"/> locates the offending value.
/// </summary>
public sealed class ConfigException : Exception
{
    public ConfigException()
        : this("config", "$", "Configuration error.")
    {
    }

    public ConfigException(string message)
        : this("config", "$", message)
    {
    }

    public ConfigException(string message, Exception innerException)
        : this("config", "$", message, innerException)
    {
    }

    public ConfigException(string code, string jsonPath, string message)
        : base(message)
    {
        Code = code;
        JsonPath = jsonPath;
    }

    public ConfigException(string code, string jsonPath, string message, Exception innerException)
        : base(message, innerException)
    {
        Code = code;
        JsonPath = jsonPath;
    }

    public string Code { get; }

    public string JsonPath { get; }
}
