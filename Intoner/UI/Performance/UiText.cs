using Dalamud.Bindings.ImGui;
using System.Globalization;

namespace Intoner.UI.Performance;

internal static class UiText
{
    private const string Ellipsis = "...";

    public sealed class CompactLabel(string text, string? abbreviation = null, bool keepEnd = true)
    {
        private (ImFontPtr Font, float Size, float Width) _metrics;
        private string _visible = string.Empty;

        public string Fit(float width)
        {
            var metrics = (ImGui.GetFont(), ImGui.GetFontSize(), width);

            if (_metrics.Equals(metrics))
                return _visible;

            string label = abbreviation is not null && Measure(text) > width ? abbreviation : text;
            _visible = ClipToWidth(label, width, Measure, keepEnd);
            _metrics = metrics;
            return _visible;
        }
    }

    private static float Measure(string text) => ImGui.CalcTextSize(text).X;

    public static string ClipToWidth(string text, float width)
        => ClipToWidth(text, width, Measure);

    internal static string ClipToWidth(string text, float width, Func<string, float> measure, bool keepEnd = false)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        if (width <= 0f)
            return string.Empty;

        if (measure(text) <= width)
            return text;

        float remaining = width - measure(Ellipsis);

        if (remaining < 0f)
            return string.Empty;

        if (keepEnd && FitWords(text, width, measure) is { } words)
            return words;

        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        int low = 0;
        int high = boundaries.Length - 1;
        string result = keepEnd ? Ellipsis : string.Empty;

        while (low < high)
        {
            int count = (low + high + 1) / 2;
            int tail = (count + 1) / 2;
            string candidate = keepEnd
                ? string.Concat(text.AsSpan(0, boundaries[count - tail]).TrimEnd(), Ellipsis, text.AsSpan(boundaries[^tail]).TrimStart())
                : text[..boundaries[count]];

            if (measure(candidate) <= (keepEnd ? width : remaining))
            {
                low = count;
                result = candidate;
            }
            else
            {
                high = count - 1;
            }
        }

        return keepEnd ? result : result + Ellipsis;
    }

    private static string? FitWords(string text, float width, Func<string, float> measure)
    {
        int first = text.IndexOf(' ');

        if (first <= 3)
            return null;

        int second = text.IndexOf(' ', first + 1);

        if (second < 0 || !text.AsSpan(second + 1).Contains(' ') || !char.IsUpper(text[second + 1]))
            return null;

        string words = string.Concat(text.AsSpan(0, first), Ellipsis, text.AsSpan(second));

        if (measure(words) <= width)
            return words;

        int length = StringInfo.GetNextTextElementLength(text);
        string initial = string.Concat(text.AsSpan(0, length), ".", text.AsSpan(second));
        return measure(initial) <= width ? initial : null;
    }
}
