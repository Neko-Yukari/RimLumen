using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using RimLumen.Core.Contracts;

namespace RimLumen.Core.Tests.RepoContracts;

[LumenTestSuite]
public static class RepoPolicyGuardSuite
{
    private static readonly string[] RecognizedErrorSinks =
    [
        "Log.",
        "LogError",
        "LogWarning",
        "LogFailureOnce",
        "TripRenderFailSafe",
        "WarnPoolExhausted",
        "DefaultDefError",
        "LastShaderPackError",
        "rejection =",
        "error =",
        "errors.Add",
        "diagnostics.Add"
    ];

    private static readonly Regex TestPollutionDirective = new(
        @"^\s*#\s*(?:if|elif)\b[^\r\n]*\b(?:TEST|TESTING|DEBUG_TEST)\b",
        RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex TestPollutionIdentifier = new(
        @"\b\w*(?:ForTesting|TestOnly|TestHook|TestingOnly)\b",
        RegexOptions.Compiled);

    private static readonly Regex FencedCodeBlock = new(
        @"```[\s\S]*?```",
        RegexOptions.Compiled);

    private static readonly Regex InlineCodeSpan = new(
        @"`[^`\r\n]+`",
        RegexOptions.Compiled);

    private static readonly Regex MarkdownLink = new(
        @"\[[^\]]+\]\(([^)\s]+)(?:\s+""[^""]*"")?\)",
        RegexOptions.Compiled);

    [LumenFact]
    public static void ProductionSourceHasNoEmptyOrSilentCatchBlocks()
    {
        string repoRoot = FindRepoRoot();
        string sourceRoot = Path.Combine(repoRoot, "Source");
        var violations = new List<string>();

        foreach (string file in EnumerateCsFiles(sourceRoot))
        {
            string text = File.ReadAllText(file);
            foreach ((int line, string body) in ExtractCatchBodies(text))
            {
                string codeOnly = StripComments(body).Trim();
                if (codeOnly.Length == 0)
                {
                    violations.Add($"{Path.GetRelativePath(repoRoot, file)}:{line} empty catch block");
                    continue;
                }

                bool rethrows = Regex.IsMatch(codeOnly, @"\bthrow\b");
                bool reports = RecognizedErrorSinks.Any(sink => codeOnly.Contains(sink, StringComparison.Ordinal));
                if (!rethrows && !reports)
                    violations.Add($"{Path.GetRelativePath(repoRoot, file)}:{line} silent catch without throw or error sink");
            }
        }

        Require(violations.Count == 0, "Catch policy violations:\n" + string.Join("\n", violations));
    }

    [LumenFact]
    public static void ProductionSourceHasNoTestPollutionMarkers()
    {
        string repoRoot = FindRepoRoot();
        string sourceRoot = Path.Combine(repoRoot, "Source");
        string showcaseRoot = Path.Combine(sourceRoot, "RimLumen.Core", "Showcase") + Path.DirectorySeparatorChar;
        var violations = new List<string>();

        foreach (string file in EnumerateCsFiles(sourceRoot))
        {
            if (file.StartsWith(showcaseRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            string text = File.ReadAllText(file);
            string rel = Path.GetRelativePath(repoRoot, file);
            foreach (Match m in TestPollutionDirective.Matches(text))
                violations.Add($"{rel}:{LineNumber(text, m.Index)} test preprocessor directive '{m.Value.Trim()}'");

            string noComments = StripComments(text);
            foreach (Match m in TestPollutionIdentifier.Matches(noComments))
                violations.Add($"{rel}:{LineNumber(noComments, m.Index)} test pollution symbol '{m.Value}'");
        }

        Require(violations.Count == 0, "Test pollution violations:\n" + string.Join("\n", violations));
    }

    [LumenFact]
    public static void TrackedMarkdownLocalLinksResolve()
    {
        string repoRoot = FindRepoRoot();
        string[] files =
        [
            "README.md",
            "WebEditor/README.md",
            "docs/api.md",
            "docs/api.en.md",
            "docs/llms.txt"
        ];

        var broken = new List<string>();
        foreach (string rel in files)
        {
            string fullPath = Path.Combine(repoRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            Require(File.Exists(fullPath), $"Missing tracked documentation file: {rel}");

            string raw = File.ReadAllText(fullPath);
            string stripped = InlineCodeSpan.Replace(FencedCodeBlock.Replace(raw, string.Empty), string.Empty);
            string baseDir = Path.GetDirectoryName(fullPath)!;

            foreach (Match match in MarkdownLink.Matches(stripped))
            {
                string target = match.Groups[1].Value.Trim();
                if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                int cut = target.IndexOfAny(['#', '?']);
                string pathPart = cut >= 0 ? target[..cut] : target;
                if (string.IsNullOrWhiteSpace(pathPart))
                    continue;

                string decoded = Uri.UnescapeDataString(pathPart);
                string resolved = Path.GetFullPath(Path.Combine(baseDir, decoded.Replace('/', Path.DirectorySeparatorChar)));
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                    broken.Add($"{rel} -> '{target}' (resolved '{resolved}')");
            }
        }

        Require(broken.Count == 0, "Broken local markdown links:\n" + string.Join("\n", broken));
    }

    [LumenFact]
    public static void ReadmeQuickstartListsAllPublicCoreEnums()
    {
        string readme = File.ReadAllText(Path.Combine(FindRepoRoot(), "README.md"));
        foreach (Type enumType in new[] { typeof(LumenSpacePlane), typeof(LumenBillboardMode), typeof(LumenBlendMode) })
        {
            foreach (string name in Enum.GetNames(enumType))
            {
                Require(Regex.IsMatch(readme, $@"\b{Regex.Escape(name)}\b"),
                    $"README.md must list {enumType.Name}.{name}.");
            }
        }
    }

    [LumenFact]
    public static void LlmsTxtHasNoLocalDecompiledReferences()
    {
        string llms = File.ReadAllText(Path.Combine(FindRepoRoot(), "docs", "llms.txt"));
        Require(!llms.Contains("Assembly-CSharp.decompiled.cs", StringComparison.OrdinalIgnoreCase),
            "docs/llms.txt must not reference local decompiled file paths.");
        Require(!Regex.IsMatch(llms, @"\bAC:\d+"),
            "docs/llms.txt must not contain internal decompiled line anchors (AC:...).");
    }

    internal static string FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RimLumen.sln")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Cannot locate RimLumen.sln above test output.");
    }

    private static IEnumerable<string> EnumerateCsFiles(string root)
    {
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string norm = file.Replace('/', '\\');
            if (norm.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            yield return file;
        }
    }

    private static IEnumerable<(int Line, string Body)> ExtractCatchBodies(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            int next = SkipTriviaOrLiteral(text, i);
            if (next > i)
            {
                i = next;
                continue;
            }

            if (IsWordAt(text, i, "catch"))
            {
                int line = LineNumber(text, i);
                int j = SkipWhitespaceAndComments(text, i + "catch".Length);
                if (j < text.Length && text[j] == '(')
                {
                    j = SkipBalanced(text, j, '(', ')');
                    j = SkipWhitespaceAndComments(text, j);
                }
                if (IsWordAt(text, j, "when"))
                {
                    j = SkipWhitespaceAndComments(text, j + "when".Length);
                    if (j < text.Length && text[j] == '(')
                    {
                        j = SkipBalanced(text, j, '(', ')');
                        j = SkipWhitespaceAndComments(text, j);
                    }
                }
                if (j < text.Length && text[j] == '{')
                {
                    int close = SkipBalanced(text, j, '{', '}');
                    yield return (line, text[(j + 1)..Math.Max(j + 1, close - 1)]);
                    i = close;
                    continue;
                }
            }
            i++;
        }
    }

    private static int SkipBalanced(string text, int openIndex, char open, char close)
    {
        int depth = 0;
        int i = openIndex;
        while (i < text.Length)
        {
            int skipped = SkipTriviaOrLiteral(text, i);
            if (skipped > i)
            {
                i = skipped;
                continue;
            }
            if (text[i] == open) depth++;
            else if (text[i] == close)
            {
                depth--;
                if (depth == 0) return i + 1;
            }
            i++;
        }
        return text.Length;
    }

    private static int SkipWhitespaceAndComments(string text, int index)
    {
        int i = index;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }
            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '/')
            {
                i = SkipLineComment(text, i);
                continue;
            }
            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
            {
                i = SkipBlockComment(text, i);
                continue;
            }
            break;
        }
        return i;
    }

    private static int SkipTriviaOrLiteral(string text, int i)
    {
        if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '/')
            return SkipLineComment(text, i);
        if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
            return SkipBlockComment(text, i);
        if (text[i] == '\'')
            return SkipQuoted(text, i + 1, '\'');

        // Raw string literal: $*"..." with >= 3 quotes
        if (text[i] == '"' || (text[i] == '$' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '@')) ||
            (text[i] == '@' && i + 1 < text.Length && text[i + 1] == '"'))
        {
            int p = i;
            bool verbatim = false;
            while (p < text.Length && (text[p] == '$' || text[p] == '@'))
            {
                if (text[p] == '@') verbatim = true;
                p++;
            }
            if (p < text.Length && text[p] == '"')
            {
                int q = p;
                while (q < text.Length && text[q] == '"') q++;
                int quoteCount = q - p;
                if (quoteCount >= 3)
                {
                    int close = text.IndexOf(new string('"', quoteCount), q, StringComparison.Ordinal);
                    return close >= 0 ? close + quoteCount : text.Length;
                }
                if (quoteCount == 2) return q;
                return verbatim ? SkipVerbatimString(text, q) : SkipQuoted(text, q, '"');
            }
        }
        return i;
    }

    private static int SkipLineComment(string text, int i)
    {
        int nl = text.IndexOf('\n', i + 2);
        return nl >= 0 ? nl + 1 : text.Length;
    }

    private static int SkipBlockComment(string text, int i)
    {
        int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
        return end >= 0 ? end + 2 : text.Length;
    }

    private static int SkipQuoted(string text, int startAfterOpen, char quote)
    {
        int i = startAfterOpen;
        while (i < text.Length)
        {
            if (text[i] == '\\') { i += 2; continue; }
            if (text[i] == quote) return i + 1;
            i++;
        }
        return text.Length;
    }

    private static int SkipVerbatimString(string text, int startAfterOpen)
    {
        int i = startAfterOpen;
        while (i < text.Length)
        {
            if (text[i] == '"')
            {
                if (i + 1 < text.Length && text[i + 1] == '"') { i += 2; continue; }
                return i + 1;
            }
            i++;
        }
        return text.Length;
    }

    private static string StripComments(string text)
    {
        var chars = text.ToCharArray();
        int i = 0;
        while (i < text.Length)
        {
            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '/')
            {
                int end = SkipLineComment(text, i);
                for (int k = i; k < end; k++)
                    if (chars[k] != '\r' && chars[k] != '\n') chars[k] = ' ';
                i = end;
                continue;
            }
            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
            {
                int end = SkipBlockComment(text, i);
                for (int k = i; k < end; k++)
                    if (chars[k] != '\r' && chars[k] != '\n') chars[k] = ' ';
                i = end;
                continue;
            }
            int next = SkipTriviaOrLiteral(text, i);
            i = next > i ? next : i + 1;
        }
        return new string(chars);
    }

    private static bool IsWordAt(string text, int index, string word)
    {
        if (index < 0 || index + word.Length > text.Length) return false;
        if (!text.AsSpan(index, word.Length).SequenceEqual(word)) return false;
        bool leftOk = index == 0 || (!char.IsLetterOrDigit(text[index - 1]) && text[index - 1] != '_');
        int after = index + word.Length;
        bool rightOk = after == text.Length || (!char.IsLetterOrDigit(text[after]) && text[after] != '_');
        return leftOk && rightOk;
    }

    private static int LineNumber(string text, int index)
    {
        int line = 1;
        for (int i = 0; i < index && i < text.Length; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
