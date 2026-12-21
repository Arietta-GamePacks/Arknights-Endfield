using System;

namespace Endfield.Plugin;

public sealed class ProviderFailure : Exception
{
    public const string Credential = "credential";
    public const string Network = "network";
    public const string Internal = "internal";
    public const string Data = "data";

    public string Category { get; }

    public string UserMessage { get; }

    public ProviderFailure(string category, string userMessage) : base(userMessage)
    {
        Category = category;
        UserMessage = userMessage;
    }
}
