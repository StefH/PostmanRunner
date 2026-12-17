using System.Text.RegularExpressions;

namespace PostmanRunner;

internal static partial class Constants
{
    private const int RegexTimeoutMilliseconds = 100;

    [GeneratedRegex(@"\{\{([^{}]+)\}\}", RegexOptions.None, RegexTimeoutMilliseconds)]
    internal static partial Regex VariableRegex();
}
