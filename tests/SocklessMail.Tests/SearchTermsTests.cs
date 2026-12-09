using MailKit.Search;
using SocklessMail.Api.Mailbox;

namespace SocklessMail.Tests;

public sealed class SearchTermsTests
{
    /// <summary>Each clause as "word|word", with "field:" and "-" where they apply.</summary>
    private static string[] Clauses(MailSearch search) =>
        search.Clauses.Select(c => string.Join('|', c.Select(t =>
            (t.Negated ? "-" : "") + (t.Field == SearchField.Any ? "" : t.Field.ToString().ToLowerInvariant() + ":") + t.Text))).ToArray();

    [Theory]
    [InlineData("invoice", new[] { "invoice" })]
    [InlineData("  invoice   march ", new[] { "invoice", "march" })]
    [InlineData("\"quarterly report\" alice", new[] { "quarterly report", "alice" })]
    [InlineData("Alice alice ALICE", new[] { "alice" })]
    [InlineData("\"unclosed phrase", new[] { "unclosed phrase" })]
    [InlineData("tab\there", new[] { "tabhere" })]
    [InlineData("re: 10:30 http://x.test", new[] { "10:30", "http://x.test" })]
    public void Words_and_phrases_are_clauses(string query, string[] expected) =>
        Assert.Equal(expected, Clauses(SearchTerms.Parse(query)));

    [Theory]
    [InlineData("invoice OR bill OR faktura", new[] { "invoice|bill|faktura" })]
    [InlineData("(invoice OR bill) march", new[] { "invoice|bill", "march" })]
    [InlineData("invoice or bill", new[] { "invoice", "or", "bill" })]
    [InlineData("OR invoice OR", new[] { "or", "invoice" })]
    [InlineData("from:Bob to:anna subject:\"q3 report\"", new[] { "from:bob", "to:anna", "subject:q3 report" })]
    [InlineData("from:bob OR from:alice", new[] { "from:bob|from:alice" })]
    [InlineData("cc:anna -spam -from:noreply", new[] { "to:anna", "-spam", "-from:noreply" })]
    [InlineData("invoice OR after:2026-01-01 bill", new[] { "invoice", "bill" })]
    public void Operators_and_alternatives_become_clauses(string query, string[] expected) =>
        Assert.Equal(expected, Clauses(SearchTerms.Parse(query)));

    [Fact]
    public void Filters_are_read_from_the_query()
    {
        var search = SearchTerms.Parse("after:2026-03-01 before:2026/6/1 has:attachment is:unread is:starred in:spam");
        Assert.Empty(search.Clauses);
        Assert.Equal(new DateOnly(2026, 3, 1), search.After);
        Assert.Equal(new DateOnly(2026, 6, 1), search.Before);
        Assert.True(search.Attachments);
        Assert.False(search.Seen);
        Assert.True(search.Flagged);
        Assert.Equal("junk", search.In);
        Assert.True(SearchTerms.Parse("is:read").Seen);
        Assert.Equal("sent", SearchTerms.Parse("IN:Sent").In);
    }

    [Fact]
    public void Account_names_one_account()
    {
        var search = SearchTerms.Parse("account:\"Jimmy@Example.org\" invoice");
        Assert.Equal("jimmy@example.org", search.Account);
        Assert.Equal(new[] { "invoice" }, Clauses(search));
        Assert.False(SearchTerms.Parse("account:work").IsEmpty);
        Assert.Null(SearchTerms.Parse("account: invoice").Account);
    }

    [Theory]
    [InlineData("after:yesterday")]
    [InlineData("before:2026-13-01")]
    [InlineData("in:somewhere")]
    [InlineData("is:important")]
    [InlineData("has:pictures")]
    public void Unknown_operator_values_are_refused(string query) =>
        Assert.Equal("q", Assert.Throws<MailboxValidationException>(() => SearchTerms.Parse(query)).Field);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\" \"  \"")]
    [InlineData("from: after: -")]
    public void Nothing_to_search_for_is_refused(string? query) =>
        Assert.Equal("q", Assert.Throws<MailboxValidationException>(() => SearchTerms.Parse(query)).Field);

    [Fact]
    public void Nothing_is_allowed_where_a_filter_alone_may_run() =>
        Assert.True(SearchTerms.Parse("", allowEmpty: true).IsEmpty);

    [Fact]
    public void Too_many_terms_or_characters_are_refused()
    {
        Assert.Throws<MailboxValidationException>(() => SearchTerms.Parse(string.Join(' ', Enumerable.Range(1, SearchTerms.MaxTerms + 1))));
        Assert.Throws<MailboxValidationException>(() => SearchTerms.Parse(new string('x', SearchTerms.MaxLength + 1)));
        Assert.Equal(SearchTerms.MaxTerms, SearchTerms.Parse(string.Join(' ', Enumerable.Range(1, SearchTerms.MaxTerms))).Clauses.Count);
    }

    [Fact]
    public void Matches_checks_fields_dates_and_left_out_words()
    {
        AddressDto[] bob = [new("Bob Builder", "bob@example.test")];
        AddressDto[] anna = [new("Anna", "anna@example.test")];
        var date = new DateTimeOffset(2026, 4, 10, 12, 0, 0, TimeSpan.Zero);
        bool Matches(string query, bool? seen = true) =>
            SearchTerms.Parse(query).Matches("Invoice for April", bob, anna, date, seen, null, null);

        Assert.True(Matches("invoice"));
        Assert.True(Matches("from:builder subject:april"));
        Assert.False(Matches("from:anna"));
        Assert.True(Matches("to:anna"));
        Assert.True(Matches("receipt OR invoice"));
        Assert.False(Matches("invoice -april"));
        Assert.True(Matches("invoice -from:anna"));
        Assert.True(Matches("after:2026-04-10 before:2026-04-11"));
        Assert.False(Matches("after:2026-04-11"));
        Assert.False(Matches("before:2026-04-10"));
        Assert.False(Matches("is:unread"));
        Assert.True(Matches("is:unread", seen: false));
        Assert.True(Matches("in:sent"), "the folder is chosen before, not here");
    }

    [Fact]
    public void The_IMAP_query_follows_the_search()
    {
        Assert.Same(SearchQuery.All, MessageFilters.ImapQuery(SearchTerms.Parse("in:sent")));
        var query = MessageFilters.ImapQuery(SearchTerms.Parse("from:bob invoice OR bill -spam after:2026-03-01 is:unread"));
        Assert.NotSame(SearchQuery.All, query);
    }
}
