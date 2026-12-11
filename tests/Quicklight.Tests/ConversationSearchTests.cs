using Quicklight.Core.Ai;
using Quicklight.Core.Models;

namespace Quicklight.Tests;

public class ConversationSearchTests
{
    static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0);

    static Conversation Conv(string id, string title, DateTime updated, bool pinned = false, params string[] texts) => new()
    {
        Id = id, Title = title, Pinned = pinned, Updated = updated,
        Messages = texts.Select((t, i) => new ChatMessage { Role = i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, Text = t }).ToList(),
    };

    // In ConversationStore.All order: pinned first, then newest.
    static readonly Conversation[] All =
    [
        Conv("pinned", "환율 계산", Now.AddDays(-3), true, "100달러 얼마야", "약 14만 원입니다.\n환율은 매일 바뀝니다."),
        Conv("new", "보고서 정리", Now.AddMinutes(-5), false, "이 표를 엑셀로 바꿔 줘", "바꿨습니다."),
        Conv("old", "", Now.AddDays(-1), false, "지금 몇 시야", "오후 3시입니다."),
    ];

    static IReadOnlyList<SearchResult> Find(string q) => ConversationSearch.Find(All, q, Now);

    [Fact] public void Empty_query_keeps_store_order()
        => Assert.Equal(["pinned", "new", "old"], Find("").Select(r => r.Target));

    [Fact] public void Filters_by_title_and_messages()
    {
        Assert.Equal(["pinned"], Find("계산").Select(r => r.Target)); // only in the title
        Assert.Equal(["new"], Find("엑셀").Select(r => r.Target));
    }

    [Fact] public void Untitled_uses_first_question()
        => Assert.Equal("지금 몇 시야", Find("")[^1].Title);

    [Fact] public void Subtitle_is_single_line()
        => Assert.DoesNotContain('\n', Find("")[0].Subtitle);

    [Fact] public void Results_open_the_conversation_and_say_when()
    {
        var r = Find("")[1];
        Assert.Equal(ResultKind.Conversation, r.Kind);
        Assert.Equal(ActionType.OpenConversation, r.Action);
        Assert.Equal("5분 전 · 바꿨습니다.", r.Subtitle);
        Assert.StartsWith("어제 · ", Find("")[2].Subtitle);
    }
}
