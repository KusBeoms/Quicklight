using Quicklight.Core.Matching;
using Quicklight.Core.Models;

namespace Quicklight.Core.Ai;

/// <summary>The launcher's "대화" scope (Ctrl+3 when Qutra is on): Qutra conversations as results, the typed text filtering them.</summary>
public static class ConversationSearch
{
    /// <param name="all">In <see cref="ConversationStore.All"/> order (pinned, then newest), kept when the query is empty.</param>
    /// <param name="messagesOf">
    /// A copy of a conversation's messages: pass <see cref="ConversationStore.MessagesOf"/> when the AI thread may be adding a reply
    /// (reading the live list without the store's lock can throw). Defaults to the live list.
    /// </param>
    public static IReadOnlyList<SearchResult> Find(IReadOnlyList<Conversation> all, string query, DateTime now, int limit = 50,
        Func<Conversation, IReadOnlyList<ChatMessage>>? messagesOf = null)
    {
        query = query.Trim();
        messagesOf ??= c => c.Messages;
        var hits = all.Select(c => (c, messages: messagesOf(c), score: 0.0));
        if (query.Length > 0)
            // ponytail: fuzzy score on the title and each message's start, same bar as the recent-files scope; a full-text index if long chats need it.
            hits = hits.Select(h => h with { score = h.messages.Select(m => Clip(m.Text, 200)).Prepend(h.c.Title).Max(t => FuzzyMatcher.Score(query, t)) })
                       .Where(h => h.score >= 50).OrderByDescending(h => h.score);
        return hits.Take(limit).Select(h => ToResult(h.c, h.messages, now, h.score)).ToList();
    }

    static SearchResult ToResult(Conversation c, IReadOnlyList<ChatMessage> messages, DateTime now, double score)
    {
        var last = messages.LastOrDefault(m => !m.IsError)?.Text ?? "";
        return new()
        {
            Title = c.Title.Length > 0 ? c.Title : OneLine(messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? "", 40),
            Subtitle = last.Length > 0 ? $"{When(c.Updated, now)} · {OneLine(last, 60)}" : When(c.Updated, now),
            Kind = ResultKind.Conversation,
            Action = ActionType.OpenConversation,
            Target = c.Id,
            Score = score,
        };
    }

    static string Clip(string s, int n) => s.Length > n ? s[..n] : s;

    static string OneLine(string s, int n) => Clip(s.ReplaceLineEndings(" ").Trim(), n);

    static string When(DateTime t, DateTime now)
    {
        var d = now - t;
        if (d < TimeSpan.FromMinutes(1)) return "방금";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes}분 전";
        if (t.Date == now.Date) return $"{(int)d.TotalHours}시간 전";
        int days = (now.Date - t.Date).Days;
        return days == 1 ? "어제" : days < 7 ? $"{days}일 전" : t.Year == now.Year ? t.ToString("M월 d일") : t.ToString("yyyy.M.d");
    }
}
