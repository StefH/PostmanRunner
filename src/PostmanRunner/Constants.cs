using System.Text.RegularExpressions;

namespace PostmanRunner;

internal static partial class Constants
{
    [GeneratedRegex(@"\{\{([^{}]+)\}\}")]
    internal static partial Regex VariableRegex();
}
