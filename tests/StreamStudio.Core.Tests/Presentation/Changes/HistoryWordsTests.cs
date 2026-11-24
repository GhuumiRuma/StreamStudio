using System.Reflection;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.Tests.Presentation.Changes;

/// <summary>Every description in the history list is plain words, with no technical terms.</summary>
public sealed class HistoryWordsTests
{
    private static readonly string[] s_jargon =
    [
        "error", "exception", "http", "oauth", "token", "scope", "401", "null", "json",
    ];

    [Fact]
    public void Every_description_is_plain_words()
    {
        var words = AllWords().ToList();

        Assert.True(words.Count > 100, "Expected every fixed line and every line made from a name to be checked.");
        foreach (var (what, text) in words)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), $"{what} is empty.");
            foreach (var term in s_jargon)
            {
                Assert.False(text.Contains(term, StringComparison.OrdinalIgnoreCase), $"{what} says \"{term}\": {text}");
            }
        }
    }

    private static IEnumerable<(string What, string Text)> AllWords()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
        foreach (var field in typeof(HistoryWords).GetFields(flags))
        {
            if (field.IsLiteral && field.FieldType == typeof(string)) yield return (field.Name, (string)field.GetRawConstantValue()!);
        }

        foreach (var method in typeof(HistoryWords).GetMethods(flags))
        {
            if (method.ReturnType != typeof(string)) continue;
            foreach (var args in ArgumentSets(method.GetParameters()))
            {
                yield return (method.Name, (string)method.Invoke(null, args)!);
            }
        }
    }

    // Every combination of the made-up values, so both sides of a choice are read.
    private static IEnumerable<object?[]> ArgumentSets(ParameterInfo[] parameters)
    {
        // The rows built from a real history item are covered by the list tests.
        if (parameters.Any(p => p.ParameterType == typeof(HistoryItem) && !IsNullable(p))) yield break;

        var sets = new List<object?[]> { Array.Empty<object?>() };
        foreach (var parameter in parameters)
        {
            sets = [.. sets.SelectMany(set => Samples(parameter).Select(sample => set.Append(sample).ToArray()))];
        }

        foreach (var set in sets) yield return set;
    }

    private static bool IsNullable(ParameterInfo parameter) => new NullabilityInfoContext().Create(parameter).WriteState == NullabilityState.Nullable;

    private static IEnumerable<object?> Samples(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        if (type == typeof(bool)) return [true, false];
        if (type == typeof(int)) return [1, 3];
        if (type == typeof(TimeSpan)) return [TimeSpan.FromSeconds(5), TimeSpan.FromHours(3)];
        if (type == typeof(DateTimeOffset)) return [new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero)];
        if (type == typeof(IReadOnlyList<string>)) return [new[] { "Glam" }, new[] { "Glam", "Pixel" }];
        if (type == typeof(HistoryItem)) return [null];
        if (type == typeof(string)) return IsNullable(parameter) ? ["Glam", null] : ["Glam"];
        throw new InvalidOperationException($"Teach this test about {type.Name} ({parameter.Name}).");
    }
}
