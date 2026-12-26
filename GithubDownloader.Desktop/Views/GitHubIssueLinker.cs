using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ColorTextBlock.Avalonia;
using GithubDownloader.Core.Providers;

namespace GithubDownloader.Desktop.Views;

/// <summary>Turns the numbers of issues in a changelog into links, as the web page of the platform does.</summary>
internal static class GitHubIssueLinker
{
    private static readonly Regex IssuePattern = new(@"(?<![\w/\\.#&])#(\d+)\b");
    // GitLab writes merge requests as !12.
    private static readonly Regex GitLabPattern = new(@"(?<![\w/\\.#&!])[#!](\d+)\b");

    public static IEnumerable<CInline> Linkify(IEnumerable<CInline> inlines, string baseUrl, ProviderKind provider, Action<string> openUrl)
    {
        foreach (CInline inline in inlines)
        {
            // Links of the changelog itself are opened under the same conditions.
            if (inline is CHyperlink link) link.Command = openUrl;
            if (inline is CHyperlink or CCode)
            {
                yield return inline;
                continue;
            }

            if (inline is CSpan span)
            {
                span.Content = Linkify(span.Content, baseUrl, provider, openUrl).ToArray();
                yield return span;
                continue;
            }

            if (inline is not CRun run || string.IsNullOrWhiteSpace(baseUrl))
            {
                yield return inline;
                continue;
            }

            MatchCollection matches = (provider == ProviderKind.GitLab ? GitLabPattern : IssuePattern).Matches(run.Text);
            if (matches.Count == 0)
            {
                yield return inline;
                continue;
            }

            int offset = 0;
            foreach (Match match in matches)
            {
                if (match.Index > offset)
                    yield return new CRun { Text = run.Text[offset..match.Index] };

                yield return new CHyperlink(new[] { new CRun { Text = match.Value } })
                {
                    Command = openUrl,
                    CommandParameter = baseUrl + (provider != ProviderKind.GitLab ? "/issues/"
                        : match.Value[0] == '!' ? "/-/merge_requests/" : "/-/issues/") + match.Groups[1].Value
                };
                offset = match.Index + match.Length;
            }

            if (offset < run.Text.Length)
                yield return new CRun { Text = run.Text[offset..] };
        }
    }
}
