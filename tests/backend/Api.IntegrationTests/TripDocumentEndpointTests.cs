using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Modules.Notifications.Application;
using TravelBooking.Modules.Notifications.Domain;
using TravelBooking.Modules.Notifications.Infrastructure;
using TravelBooking.Modules.Notifications.Ports;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The travel documents end to end (ADR 0053): the customer's own PDF and no one else's (F-141), nothing without a confirmed
/// booking (F-142), emailed again once per key and three times a day however the requests arrive (F-139, F-140), and a
/// confirmation that is sent even when the PDF cannot be made (F-138).
/// </summary>
public sealed class TripDocumentEndpointTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_customer_downloads_their_own_pdf_which_no_cache_may_keep()
    {
        var token = Token();
        var order = await BookedOrder(token);

        using var response = await Send(HttpMethod.Get, $"/api/v1/orders/{order}/trip-document", token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        response.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        response.Content.Headers.ContentDisposition.FileName.ShouldBe($"ahlan-trips-{order.ToString("N")[..8]}.pdf"); // no name, no reference
        (response.Headers.CacheControl!.NoStore, response.Headers.CacheControl.Private).ShouldBe((true, true));
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync(Ct), 0, 5).ShouldBe("%PDF-");
    }

    [Fact]
    public async Task F141_another_customers_order_is_not_found_and_nobody_signed_in_is_refused()
    {
        var order = await BookedOrder(Token());
        var other = Token();

        (await Problem(await Send(HttpMethod.Get, $"/api/v1/orders/{order}/trip-document", other))).ShouldBe((HttpStatusCode.NotFound, "order-not-found"));
        (await Problem(await Resend(order, other))).ShouldBe((HttpStatusCode.NotFound, "order-not-found"));
        (await Send(HttpMethod.Get, $"/api/v1/orders/{order}/trip-document", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Resend(order, null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Requests(order)).ShouldBeEmpty();
    }

    [Fact]
    public async Task F142_an_order_without_a_confirmed_booking_has_no_documents()
    {
        var token = Token();
        var order = await ReadyOrder(token);

        (await Problem(await Send(HttpMethod.Get, $"/api/v1/orders/{order}/trip-document", token))).ShouldBe((HttpStatusCode.Conflict, "no-documents"));
        (await Problem(await Resend(order, token))).ShouldBe((HttpStatusCode.Conflict, "no-documents"));
        (await Problem(await Send(HttpMethod.Post, $"/api/v1/orders/{order}/trip-document-resends", token))).ShouldBe((HttpStatusCode.BadRequest, "idempotency-key-required"));
    }

    [Fact]
    public async Task Downloads_are_limited_per_customer()
    {
        var token = Token();
        var order = await ReadyOrder(token);
        for (var i = 0; i < 20; i++)
        {
            (await Send(HttpMethod.Get, $"/api/v1/orders/{order}/trip-document", token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        var refused = await Send(HttpMethod.Get, $"/api/v1/orders/{order}/trip-document", token);

        refused.Headers.RetryAfter.ShouldNotBeNull();
        (await Problem(refused)).ShouldBe((HttpStatusCode.TooManyRequests, "rate-limited"));
        (await Send(HttpMethod.Get, $"/api/v1/orders/{order}/trip-document", Token())).StatusCode.ShouldBe(HttpStatusCode.NotFound); // another customer's own budget
    }

    [Fact]
    public async Task F139_the_same_key_in_parallel_is_one_request_and_one_email_with_the_pdf()
    {
        var token = Token();
        var order = await BookedOrder(token);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Resend(order, token, "same-key")));

        answers.ShouldAllBe(a => a.StatusCode == HttpStatusCode.Accepted);
        var ids = await Task.WhenAll(answers.Select(async a => (await a.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("requestId").GetGuid()));
        ids.Distinct().Count().ShouldBe(1);
        (await Requests(order)).ShouldHaveSingleItem().Id.ShouldBe(ids[0]);

        await Run("orders.outbox");
        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);

        var email = EmailsAbout(order).Where(e => e.Subject == "Your travel documents").ShouldHaveSingleItem();
        var attachment = email.Attachments.ShouldNotBeNull().ShouldHaveSingleItem();
        attachment.ContentType.ShouldBe("application/pdf");
        Encoding.ASCII.GetString(attachment.Content, 0, 5).ShouldBe("%PDF-");
        email.TextBody.ShouldContain("attached as a PDF");
        email.ToString().ShouldNotContain("%PDF");
        (await Notices(order)).Count(n => n.Kind == NoticeTemplates.TripDocumentsResent).ShouldBe(1);
    }

    [Fact]
    public async Task F140_parallel_requests_with_different_keys_never_pass_the_daily_limit()
    {
        var token = Token();
        var order = await BookedOrder(token);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Resend(order, token, $"key-{i}")));

        answers.Count(a => a.StatusCode == HttpStatusCode.Accepted).ShouldBeLessThanOrEqualTo(3);
        foreach (var refused in answers.Where(a => a.StatusCode != HttpStatusCode.Accepted))
        {
            (await Problem(refused)).Type.ShouldBeOneOf("resend-limit-reached", "concurrency-conflict");
        }

        // Whatever the race left is filled one by one, and then the day is over.
        for (var i = 0; i < 3; i++)
        {
            (await Resend(order, token, $"later-{i}")).Dispose();
        }

        (await Problem(await Resend(order, token, "one-more"))).ShouldBe((HttpStatusCode.TooManyRequests, "resend-limit-reached"));
        (await Requests(order)).Select(r => r.Sequence).Order().ShouldBe([1, 2, 3]);
    }

    [Fact]
    public async Task The_confirmation_email_carries_the_pdf()
    {
        var order = await BookedOrder(Token());

        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);

        var email = EmailsAbout(order).ShouldHaveSingleItem();
        email.Subject.ShouldBe("Your booking is confirmed");
        email.Attachments.ShouldNotBeNull().ShouldHaveSingleItem().FileName.ShouldStartWith("ahlan-trips-");
    }

    [Theory]
    [InlineData(true)] // the renderer throws
    [InlineData(false)] // the document is larger than an email may carry
    public async Task F138_a_confirmation_is_sent_without_the_pdf_when_it_cannot_be_made(bool throws)
    {
        var order = await BookedOrder(Token());
        await Run("orders.outbox");
        using var host = api.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddScoped<ITripDocuments>(_ => new BrokenDocuments(throws))));

        await Run(SendNotificationsJob.Name, host);

        var email = EmailsAbout(order, host).ShouldHaveSingleItem();
        email.Attachments.ShouldBeNull();
        email.TextBody.ShouldContain("You can download your travel documents from your booking page");
        email.TextBody.ShouldNotContain("attached");
        (await Notices(order)).ShouldHaveSingleItem().Status.ShouldBe(NotificationStatus.Accepted);
    }

    // ---------- Helpers ----------

    private sealed class BrokenDocuments(bool throws) : ITripDocuments
    {
        public Task<TripDocument?> RenderAsync(Guid orderId, CancellationToken cancellationToken) => throws
            ? throw new InvalidOperationException("no font")
            : Task.FromResult<TripDocument?>(new TripDocument("big.pdf", new byte[SendNotificationsJob.MaxAttachmentBytes + 1]));
    }

    private static string Token() => TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);

    private async Task<Guid> BookedOrder(string token)
    {
        var order = await ReadyOrder(token);
        using var checkout = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/checkout", token, new { paymentMethodToken = Integrations.Payments.Mock.MockPaymentMethods.Approved }, $"pay-{Guid.NewGuid():N}");
        (await checkout.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("outcome").GetString().ShouldBe("Booked");
        return order;
    }

    private async Task<Guid> ReadyOrder(string token)
    {
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd");
        var found = await Read(await Send(HttpMethod.Post, "/api/v1/flights/searches", null, new { origin = "LHR", destination = "JFK", departureDate = departure }));
        var searchId = found.GetProperty("searchId").GetGuid();
        var offerId = found.GetProperty("offers")[0].GetProperty("offerId").GetGuid();
        var selectedOfferId = (await Read(await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token, new { searchId, offerId }))).GetProperty("selectedOfferId").GetGuid();
        await Read(await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selectedOfferId}/revalidations", token));
        var order = (await Read(await Send(HttpMethod.Post, "/api/v1/orders", token, new { selectedOfferId }, $"order-{Guid.NewGuid():N}"))).GetProperty("orderId").GetGuid();
        await Read(await Send(HttpMethod.Put, $"/api/v1/orders/{order}/travellers", token, new
        {
            contact = new { email = "ada@example.com", phone = "+447700900123" },
            travellers = new[] { new { type = "Adult", givenNames = "Ada", surname = "Lovelace", dateOfBirth = "1990-12-10", gender = "Female" } },
        }));
        return order;
    }

    private Task<HttpResponseMessage> Resend(Guid order, string? token, string? key = "key-1") =>
        Send(HttpMethod.Post, $"/api/v1/orders/{order}/trip-document-resends", token, null, key);

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string? token, object? body = null, string? key = null)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<(HttpStatusCode Status, string? Type)> Problem(HttpResponseMessage response) =>
        (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString());

    private async Task<List<TripDocumentResendRequest>> Requests(Guid order)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<TripDocumentResendRequest>().AsNoTracking().Where(r => r.OrderId == order).ToListAsync(Ct);
    }

    private async Task<List<Notification>> Notices(Guid order)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Notifications.AsNoTracking().Where(n => n.OrderId == order).ToListAsync(Ct);
    }

    private IReadOnlyList<EmailMessage> EmailsAbout(Guid order, WebApplicationFactory<Program>? host = null) =>
        [.. (host ?? api).Services.GetRequiredService<RecordingEmailSender>().Sent.Where(m => m.TextBody.Contains(order.ToString(), StringComparison.Ordinal))];

    private async Task Run(string job, WebApplicationFactory<Program>? host = null)
    {
        var services = (host ?? api).Services;
        var schedule = services.GetServices<BackgroundJobSchedule>().Single(s => s.Name == job);
        using var scope = services.CreateScope();
        await ((IBackgroundJob)scope.ServiceProvider.GetRequiredService(schedule.JobType)).RunOnceAsync(Ct);
    }
}
