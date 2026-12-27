using System.Globalization;
using System.Text.RegularExpressions;

namespace DamianH.HubSpot.MockServer.Policies;

public sealed class FaultRule
{
    public string Id { get; set; } = string.Empty;
    public string PathPattern { get; set; } = "*"; // Glob (* wildcard) or prefix match
    public string? Method { get; set; } // null/empty = any HTTP method
    public int? StatusCode { get; set; } = 500;
    public int LatencyMs { get; set; }
    public double Probability { get; set; } = 1.0; // 0.0..1.0
    public string? ErrorCategory { get; set; } = "INTERNAL_ERROR";
    public string? ErrorMessage { get; set; } = "Injected simulator fault";
    public int? RemainingCount { get; set; } // null = unlimited
    public bool Enabled { get; set; } = true;
}

public sealed class FaultInjectionStore
{
    private readonly Lock _lock = new();
    private readonly List<FaultRule> _rules = [];
    private long _nextId = 1;

    public IReadOnlyList<FaultRule> GetRules()
    {
        lock (_lock) return _rules.ToList();
    }

    public FaultRule AddRule(FaultRule rule)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                rule.Id = (_nextId++).ToString(CultureInfo.InvariantCulture);
            }
            _rules.Add(rule);
            return rule;
        }
    }

    public bool RemoveRule(string id)
    {
        lock (_lock)
        {
            var idx = _rules.FindIndex(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            _rules.RemoveAt(idx);
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock) _rules.Clear();
    }

    public FaultRule? MatchAndConsume(string method, string path)
    {
        lock (_lock)
        {
            foreach (var rule in _rules)
            {
                if (!rule.Enabled) continue;
                if (rule.RemainingCount is <= 0) continue;
                if (!string.IsNullOrWhiteSpace(rule.Method) &&
                    !string.Equals(rule.Method, method, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!MatchesPath(rule.PathPattern, path)) continue;
                if (rule.Probability < 1.0 && Random.Shared.NextDouble() > rule.Probability) continue;

                if (rule.RemainingCount.HasValue)
                {
                    rule.RemainingCount--;
                }

                return rule;
            }
            return null;
        }
    }

    private static bool MatchesPath(string pattern, string path)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern == "*") return true;
        if (!pattern.Contains('*', StringComparison.Ordinal))
        {
            return path.StartsWith(pattern, StringComparison.OrdinalIgnoreCase);
        }

        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + "$";
        return Regex.IsMatch(path, regex, RegexOptions.IgnoreCase);
    }
}
