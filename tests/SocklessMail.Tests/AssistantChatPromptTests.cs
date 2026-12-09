using NodaTime;
using SocklessMail.Api.Assistant;

namespace SocklessMail.Tests;

/// <summary>The chat with the mailbox: earlier turns go with the next search and answer.</summary>
public sealed class AssistantChatPromptTests
{
    private static readonly LocalDate Today = new(2026, 12, 9);

    [Fact]
    public void A_follow_up_search_sees_the_earlier_questions()
    {
        var prompt = AssistantPrompts.Search("and the notice period?", Today, "English", ["When does the\nlease end?"]);

        Assert.Contains("The user asked before, in the same conversation", prompt);
        Assert.Contains("- When does the lease end?\n", prompt);
        Assert.EndsWith("Request: and the notice period?\nQuery:", prompt);
        Assert.DoesNotContain("asked before", AssistantPrompts.Search("lease", Today, "English"));
    }

    [Fact]
    public void Questions_about_what_comes_search_the_mail_sent_before()
    {
        var search = AssistantPrompts.Search("Händer det något imorgon?", Today, "Swedish");
        Assert.Contains("never later than today", search);
        Assert.Contains("Request: is anything happening tomorrow?\nQuery: after:2026-11-25\n", search);

        var answer = AssistantPrompts.Answer("Händer det något imorgon?", ["[1]"], Today, "Swedish");
        Assert.Contains("count from that email's Date", answer);
    }

    [Fact]
    public void Earlier_answers_go_without_their_citations_and_only_the_last_few()
    {
        var turns = Enumerable.Range(1, 6).Select(i => new ChatTurn($"Question {i}", $"Answer {i} [1][2].")).ToList();
        turns.Add(new ChatTurn(" ", "dropped"));
        var history = AssistantPrompts.History(turns);

        Assert.Equal(AssistantPrompts.MaxChatTurns, history.Count);
        Assert.Equal(("Question 3", "Answer 3."), history[0]);
        Assert.Equal(("Question 6", "Answer 6."), history[^1]);
        var long_ = AssistantPrompts.History([new ChatTurn("q", new string('a', 5000))]);
        Assert.Equal(AssistantPrompts.MaxHistoryAnswerLength + 1, long_[0].Answer.Length);

        var prompt = AssistantPrompts.Answer("And the notice period?", ["[1]\nSubject: Lease"], Today, "English", history);
        Assert.Contains("Earlier in this conversation", prompt);
        Assert.Contains("User: Question 6\nYou: Answer 6.\n", prompt);
        Assert.DoesNotContain("Earlier in this conversation", AssistantPrompts.Answer("Why?", ["[1]"], Today, "English"));
    }
}
