using System.Net;
using System.Text;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.BuildingBlocks.Providers.Http;

namespace TravelBooking.BuildingBlocks.UnitTests;

/// <summary>F-81 (FLT-07, ADR 0040): supplier traffic never carries personal or card data into logs or error messages. Synthetic data only.</summary>
public sealed class SupplierRedactionTests
{
    // Synthetic personal and card data, as suppliers echo it back.
    private static readonly string[] _pii =
    [
        "Testina", "Examplesson", "testina.examplesson@example.test", "+44 20 7946 0958", "1990-04-01", "XX1234567", "1 Test Street", "TE5 7ST",
        "4242424242424242", "4242 4242 4242 4242", "Testville", "987", "2079460958",
    ];

    private const string _amadeusTraveler = """
        {"errors":[{"code":477,"title":"INVALID FORMAT","detail":"travelers[0] rejected"}],
         "data":{"travelers":[{"id":"1","dateOfBirth":"1990-04-01","name":{"firstName":"Testina","lastName":"Examplesson"},"gender":"FEMALE",
           "contact":{"emailAddress":"testina.examplesson@example.test","phones":[{"deviceType":"MOBILE","countryCallingCode":"44","number":"2079460958"}]},
           "documents":[{"documentType":"PASSPORT","number":"XX1234567","expiryDate":"2030-01-01","nationality":"GB"}]}]}}
        """;

    private const string _duffelPassenger = """
        {"errors":[{"type":"validation_error","code":"invalid_passenger","title":"Bad passenger"}],
         "data":{"passengers":[{"id":"pas_0001","given_name":"Testina","family_name":"Examplesson","born_on":"1990-04-01","email":"testina.examplesson@example.test",
           "phone_number":"+44 20 7946 0958","identity_documents":[{"unique_identifier":"XX1234567","type":"passport"}]}]}}
        """;

    private const string _stripeBilling = """
        {"error":{"type":"card_error","code":"card_declined","payment_method":{"id":"pm_123","billing_details":{"name":"Testina Examplesson","email":"testina.examplesson@example.test",
          "address":{"line1":"1 Test Street","city":"Testville","postal_code":"TE5 7ST"}},"card":{"number":4242424242424242,"cvc":"987","exp_month":12,"exp_year":2030}}}}
        """;

    [Theory]
    [InlineData(_amadeusTraveler)]
    [InlineData(_duffelPassenger)]
    [InlineData(_stripeBilling)]
    public void F81_json_loses_names_emails_phones_birth_dates_documents_addresses_card_data(string body)
    {
        var redacted = SupplierRedaction.Redact(body, max: 5000).Value;

        foreach (var value in _pii)
        {
            redacted.ShouldNotContain(value);
        }
    }

    [Fact]
    public void F81_free_text_loses_emails_card_like_and_phone_numbers()
    {
        var redacted = SupplierRedaction.Redact(
            "Passenger testina.examplesson@example.test paid with 4242 4242 4242 4242 (also 4242-4242-4242-4242), call +44 20 7946 0958, born 1990-04-01").Value;

        redacted.ShouldBe("Passenger [email] paid with [number] (also [number]), call [phone], born [date]");
    }

    [Theory]
    [InlineData("passengerName")]
    [InlineData("guestName")]
    [InlineData("holderName")]
    [InlineData("travelerName")]
    [InlineData("contactPhone")]
    [InlineData("contactEmail")]
    [InlineData("emergencyContact")]
    [InlineData("emergency_contact_phone")]
    [InlineData("birthDate")]
    [InlineData("birth_date")]
    [InlineData("dateOfBirthUtc")]
    [InlineData("travelerDob")]
    [InlineData("documentNumber")]
    [InlineData("document_no")]
    [InlineData("passportNo")]
    [InlineData("docNumber")]
    [InlineData("postalAddress")]
    [InlineData("billingAddress")]
    [InlineData("homeZip")]
    [InlineData("cardPan")]
    [InlineData("card_cvc")]
    [InlineData("mobileNumber")]
    [InlineData("streetLine")]
    [InlineData("guestNationality")]
    public void F81_compound_personal_data_keys_are_redacted(string key)
    {
        var redacted = SupplierRedaction.Redact("{\"data\":{\"" + key + "\":\"Testina Examplesson XX1234567\"}}").Value;

        redacted.ShouldNotContain("Testina");
        redacted.ShouldNotContain("XX1234567");
        redacted.ShouldContain("[redacted]");
    }

    [Fact]
    public void Ids_and_codes_survive_the_key_stems()
    {
        var redacted = SupplierRedaction.Redact("""
            {"iataCode":"LHR","carrierCode":"BA","flightNumber":"117","offerId":"off_0001","bookingReference":"ABC123","status":"CONFIRMED",
             "code":"477","documentType":"PASSPORT","cardBrand":"visa","expand":"latest","company":"ACME","occupancy":"2"}
            """).Value;

        foreach (var value in new[] { "LHR", "BA", "117", "off_0001", "ABC123", "CONFIRMED", "477", "PASSPORT", "visa", "latest", "ACME" })
        {
            redacted.ShouldContain($"\"{value}\"");
        }

        redacted.ShouldNotContain("[redacted]");
    }

    [Theory]
    [InlineData("call 020 7946 0958 now")]
    [InlineData("call (020) 7946-0958 now")]
    [InlineData("call 2079460958 now")]
    public void F81_unprefixed_phone_numbers_are_masked(string text)
    {
        SupplierRedaction.Redact(text).Value.ShouldBe("call [phone] now");
    }

    [Fact]
    public void Codes_ids_and_http_status_survive()
    {
        var redacted = SupplierRedaction.Redact("""{"errors":[{"status":400,"code":477,"detail":"offer off_0001 expired","source":{"pointer":"/data/id"}}]}""").Value;

        redacted.ShouldContain("477");
        redacted.ShouldContain("off_0001");
        redacted.ShouldContain("/data/id");
        SupplierRedaction.Code("HTTP 402, Stripe card_error/card_declined").Value.ShouldBe("HTTP 402, Stripe card_error/card_declined");
        SupplierRedaction.Code("Amadeus error code 477, 4926").Value.ShouldBe("Amadeus error code 477, 4926");
    }

    [Fact]
    public void Code_with_other_characters_is_redacted_as_text()
    {
        var redacted = SupplierRedaction.Code("HTTP 400, Stripe card_error/testina.examplesson@example.test").Value;

        redacted.ShouldNotContain("testina");
        redacted.ShouldContain("[email]");
    }

    [Fact]
    public void Invalid_json_is_redacted_as_text()
    {
        var redacted = SupplierRedaction.Redact("""{"name":"Testina", "email": "testina.examplesson@example.test" """).Value;

        redacted.ShouldNotContain("testina.examplesson@example.test");
        redacted.ShouldContain("[email]");
    }

    [Fact]
    public void Output_is_clipped()
    {
        SupplierRedaction.Redact(new string('a', 1000)).Value.Length.ShouldBe(SupplierRedaction.DefaultMaxLength);
        SupplierRedaction.Redact(new string('a', 1000), max: 10).Value.Length.ShouldBe(10);
        SupplierRedaction.Redact(null).Value.ShouldBeEmpty();
        default(RedactedText).ToString().ShouldBeEmpty();
    }

    [Fact]
    public async Task F81_failure_description_is_redacted_before_the_error()
    {
        using var client = new HttpClient(new EchoHandler(HttpStatusCode.BadRequest, _duffelPassenger)) { BaseAddress = new Uri("https://supplier.example.test/") };
        using var request = new HttpRequestMessage(HttpMethod.Post, "orders");

        var result = await SupplierHttp.SendAsync(client, request, TimeSpan.FromSeconds(5), SupplierCallKind.Write, TestContext.Current.CancellationToken,
            describeFailure: response => response.Body); // an adapter that (wrongly) passes the body through

        result.Error.Kind.ShouldBe(ProviderErrorKind.InvalidRequest);
        result.Error.Message.ShouldStartWith("HTTP 400, ");
        foreach (var value in _pii)
        {
            result.Error.Message.ShouldNotContain(value);
        }
    }

    private sealed class EchoHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
