using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NovaDesktop;

internal static class MynoExampleResponder
{
    private static string Normalize(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        return string.Join(" ", Regex.Matches(normalized, @"[\p{L}\p{N}]+").Select(m => m.Value));
    }

    public static string? Find(string modelPath, string prompt, bool normalMode)
    {
        string query = Normalize(prompt);
        if (normalMode && (query is "wie geht es dir" or "wie gehts dir" or "wie gehts" or "wie geht es" or "wie gehts dir heute"))
            return "Danke der Nachfrage! Ich bin bereit. Wobei kann ich dir heute helfen?";
        if (normalMode && (query is "how are you" or "how are you doing" or "how is it going"))
            return "Thanks for asking! I'm ready to help. What would you like to work on?";
        if (normalMode && (query is "hallo" or "hi" or "hey"))
            return "Hallo! Wobei kann ich dir helfen?";
        if (normalMode && query == "hello")
            return "Hello! What can I help you with?";

        string examples = Path.ChangeExtension(modelPath, ".examples.jsonl");
        if (!File.Exists(examples) || query.Length == 0) return null;
        var queryWords = query.Split(' ').ToHashSet();
        string? best = null;
        double bestScore = 0;
        foreach (var line in File.ReadLines(examples, Encoding.UTF8))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                string q = Normalize(root.GetProperty("prompt").GetString() ?? "");
                string answer = root.GetProperty("response").GetString() ?? "";
                if (q.Length == 0 || answer.Length == 0) continue;
                if (q == query) return answer;
                var words = q.Split(' ').ToHashSet();
                if (words.Count < 4 || queryWords.Count < 4) continue;
                if (!words.Where(w => w.Any(char.IsDigit)).ToHashSet()
                    .SetEquals(queryWords.Where(w => w.Any(char.IsDigit)))) continue;
                double score = (double)words.Intersect(queryWords).Count() / words.Union(queryWords).Count();
                if (score > bestScore) { bestScore = score; best = answer; }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        return bestScore >= 0.88 ? best : null;
    }
}
