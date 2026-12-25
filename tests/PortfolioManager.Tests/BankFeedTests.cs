using System.Net;
using System.Text;
using System.Text.Json;
using PortfolioManager.Core.BankFeeds;

namespace PortfolioManager.Tests;

public class BankFeedTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Transaction_amount_is_minor_units_and_debits_are_negative()
    {
        var t = RedbarkApiClient.ReadTransaction(Json("""
            { "id": "txn_1", "status": "posted", "date": "2026-08-20", "description": "COLES 1234 RICHMOND",
              "amount": { "amount": -4250, "currency": "aud" }, "direction": "debit" }
            """))!;
        Assert.Equal(-42.50m, t.Amount);
        Assert.Equal(new DateOnly(2026, 8, 20), t.Date);
        Assert.Equal("AUD", t.Currency);
        Assert.True(t.Posted);
        Assert.Equal("COLES 1234 RICHMOND", t.ToBankTransaction().Description);
    }

    [Fact]
    public void Direction_fixes_the_sign_if_the_amount_is_unsigned()
    {
        var t = RedbarkApiClient.ReadTransaction(Json("""
            { "id": "txn_2", "date": "2026-08-20", "amount": { "amount": 1999, "currency": "aud" }, "direction": "debit", "merchant_name": "Netflix" }
            """))!;
        Assert.Equal(-19.99m, t.Amount);
        Assert.Equal("Netflix", t.Description);
    }

    [Fact]
    public void Pending_and_zero_decimal_currencies_are_read()
    {
        var t = RedbarkApiClient.ReadTransaction(Json("""
            { "id": "txn_3", "status": "pending", "date": "2026-08-21", "amount": { "amount": 500, "currency": "jpy" } }
            """))!;
        Assert.False(t.Posted);
        Assert.Equal(500m, t.Amount);
        Assert.Equal("Bank transaction", t.Description);
    }

    [Fact]
    public void Transaction_without_id_date_or_amount_is_skipped()
    {
        Assert.Null(RedbarkApiClient.ReadTransaction(Json("""{ "date": "2026-08-20", "amount": { "amount": 1, "currency": "aud" } }""")));
        Assert.Null(RedbarkApiClient.ReadTransaction(Json("""{ "id": "x", "amount": { "amount": 1, "currency": "aud" } }""")));
        Assert.Null(RedbarkApiClient.ReadTransaction(Json("""{ "id": "x", "date": "2026-08-20" }""")));
    }

    [Fact]
    public void Account_label_has_bank_name_and_number()
    {
        var a = RedbarkApiClient.ReadAccount(Json("""
            { "id": "acct_9", "category": "banking", "name": "Everyday", "nickname": "Bills",
              "institution": { "name": "ANZ" }, "account_number": "xxxx1234", "currency": "aud" }
            """))!;
        Assert.Equal("ANZ Bills xxxx1234", a.Name);
        Assert.Equal("AUD", a.Currency);
        Assert.Equal("banking", a.Category);
    }

    [Fact]
    public void Pick_new_skips_seen_pending_early_and_foreign()
    {
        RedbarkTransaction T(string id, int day, bool posted = true, string cur = "AUD") =>
            new(id, new DateOnly(2026, 8, day), "x", 1m, cur, posted);
        var (fresh, foreign) = BankFeedService.PickNew(
            [T("a", 1), T("b", 10), T("c", 11, posted: false), T("d", 12, cur: "USD"), T("e", 13), T("e", 13)],
            new DateOnly(2026, 8, 5), "AUD", new HashSet<string> { "b" });
        Assert.Equal(["e"], fresh.Select(t => t.Id));
        Assert.Equal(1, foreign);
    }

    [Fact]
    public void Zero_amount_notices_on_loan_accounts_are_left_out()
    {
        var day = new DateOnly(2026, 12, 1);
        var (fresh, foreign) = BankFeedService.PickNew(
            [new("rate", day, "INTEREST RATE CHANGE", 0m, "AUD", true), new("int", day, "INTEREST", -12.34m, "AUD", true)],
            day, "AUD", new HashSet<string>());
        Assert.Equal(["int"], fresh.Select(t => t.Id));
        Assert.Equal(0, foreign);
    }

    [Fact]
    public void Window_looks_back_a_week_past_the_newest_line_but_not_before_the_start()
    {
        var today = new DateOnly(2026, 12, 5);
        Assert.Equal((new DateOnly(2026, 11, 1), today), BankFeedService.Window(new DateOnly(2026, 11, 1), null, today));
        Assert.Equal((new DateOnly(2026, 11, 24), today), BankFeedService.Window(new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1), today));
        Assert.Equal((new DateOnly(2026, 11, 30), today), BankFeedService.Window(new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 1), today));
        Assert.Equal((today, today), BankFeedService.Window(new DateOnly(2027, 1, 1), null, today));
    }

    [Fact]
    public void Start_date_is_day_after_last_import_or_90_days_back()
    {
        var today = new DateOnly(2026, 12, 5);
        Assert.Equal(new DateOnly(2026, 11, 2), BankFeedService.StartDate(new DateOnly(2026, 11, 1), today));
        Assert.Equal(today.AddDays(-90), BankFeedService.StartDate(null, today));
    }

    [Fact]
    public void Error_messages_are_plain_english()
    {
        Assert.Contains("didn't accept the API key", RedbarkApiClient.ErrorMessage(HttpStatusCode.Unauthorized, ""));
        Assert.Contains("subscription has ended", RedbarkApiClient.ErrorMessage(HttpStatusCode.Forbidden,
            """{ "error": { "code": "subscription_required", "message": "No plan" } }"""));
        Assert.Equal("Redbark answered 400: bad from", RedbarkApiClient.ErrorMessage(HttpStatusCode.BadRequest,
            """{ "error": { "code": "invalid", "message": "bad from" } }"""));
    }

    [Fact]
    public async Task Client_sends_key_and_version_and_follows_pages()
    {
        var handler = new FakeHandler();
        var api = new RedbarkApiClient(new HttpClient(handler) { BaseAddress = RedbarkApiClient.DefaultBaseAddress });
        var list = await api.GetTransactionsAsync("rbk_live_abc", "acct_1", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));

        Assert.Equal(["txn_b", "txn_a"], list.Select(t => t.Id));
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("Bearer rbk_live_abc", r.Headers.Authorization!.ToString());
            Assert.Equal(RedbarkApiClient.ApiVersion, r.Headers.GetValues("Redbark-Version").Single());
        });
        Assert.Contains("account=acct_1&from=2026-08-01&to=2026-08-31", handler.Requests[0].RequestUri!.Query);
        Assert.Equal(2, handler.Requests.Count);
    }

    private const string Page1 = """
        { "object": "list", "data": [ { "id": "txn_a", "status": "posted", "date": "2026-08-20", "amount": { "amount": 100, "currency": "aud" } } ],
          "next_page_url": "https://api.redbark.com/v2/transactions?page=2" }
        """;

    private const string Page2 = """
        { "object": "list", "data": [ { "id": "txn_b", "status": "posted", "date": "2026-08-02", "amount": { "amount": -100, "currency": "aud" } } ],
          "next_page_url": null }
        """;

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var body = Requests.Count == 1 ? Page1 : Page2;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
