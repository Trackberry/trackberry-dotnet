using System.Net;
using System.Text.Json.Nodes;
using System.Web;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

/// <summary>The ERP sync helpers against a fake server: what they look up, what they write, and what they skip.</summary>
public class ErpSyncTests
{
    // ------------------------------------------------------------------ fixtures

    /// <summary>The spec's product example, reshaped into Acme Produce's article 11049 / 21.</summary>
    private static JsonNode StoredProduct(string id = "prd_310", Action<JsonObject>? edit = null)
    {
        var node = Spec.ExampleNode("/products", "get")["data"]![0]!.DeepClone();
        var product = node.AsObject();
        product["id"] = id;
        product["sku"] = "AVO-HASS-4KG";
        product["description"] = "Hass avocado, 4 kg box";
        product["unit"] = "box";
        product["erp_article_number"] = "11049";
        product["erp_sub_article_number"] = "21";
        product["produce"] = "avocado";
        product["variety"] = "Hass";
        product["calibre"] = "18";
        product["pack_format"] = "4 kg";
        product["origin_country"] = "PE";
        product["organic"] = false;
        product["discontinued_at"] = null;
        edit?.Invoke(product);
        return node;
    }

    private static ErpProduct Avocado(Action<ErpProductDraft>? edit = null)
    {
        var draft = new ErpProductDraft();
        edit?.Invoke(draft);
        return draft.Build();
    }

    /// <summary>The item matching <see cref="StoredProduct"/> field for field (init-only properties, so the tests edit a draft).</summary>
    private sealed class ErpProductDraft
    {
        public string? Sku = "AVO-HASS-4KG";
        public string? Description = "Hass avocado, 4 kg box";
        public string? Unit = "box";
        public string? ErpArticleNumber = "11049";
        public string? ErpSubArticleNumber = "21";
        public string? Produce = "avocado";
        public string? Variety = "Hass";
        public string? Calibre = "18";
        public string? PackFormat = "4 kg";
        public string? OriginCountry = "PE";
        public bool? Organic = false;
        public bool Discontinued;

        public ErpProduct Build() => new()
        {
            Sku = Sku,
            Description = Description,
            Unit = Unit,
            ErpArticleNumber = ErpArticleNumber,
            ErpSubArticleNumber = ErpSubArticleNumber,
            Produce = Produce,
            Variety = Variety,
            Calibre = Calibre,
            PackFormat = PackFormat,
            OriginCountry = OriginCountry,
            Organic = Organic,
            Discontinued = Discontinued,
        };
    }

    private static string ProductPage(bool hasMore = false, params JsonNode[] products) =>
        Spec.Page("/products", products, hasMore);

    private static string CompanyPage(bool hasMore = false, params JsonNode[] companies) =>
        Spec.Page("/companies", companies, hasMore);

    /// <summary>The spec's company example as Acme Produce, a customer.</summary>
    private static JsonNode StoredCompany(string id = "cmp_77", Action<JsonObject>? edit = null)
    {
        var node = Spec.ExampleNode("/companies", "get")["data"]![0]!.DeepClone();
        var company = node.AsObject();
        company["id"] = id;
        company["name"] = "Acme Produce";
        company["roles"] = new JsonArray("customer");
        company["country"] = "ES";
        company["erp_code"] = "C-1001";
        company["aliases"] = new JsonArray();
        edit?.Invoke(company);
        return node;
    }

    private static JsonObject Body(FakeHandler fake, int index) => JsonNode.Parse(fake.Requests[index].Body!)!.AsObject();

    private static string[] Keys(JsonObject body) => body.Select(pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray();

    private static System.Collections.Specialized.NameValueCollection Query(FakeHandler fake, int index) => HttpUtility.ParseQueryString(fake.Requests[index].Uri.Query);

    // ------------------------------------------------------------------ products

    [Fact]
    public async Task A_new_article_is_looked_up_by_its_erp_numbers_then_by_sku_then_created_with_all_five_attributes()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage())
            .Json(HttpStatusCode.OK, ProductPage())
            .Json(HttpStatusCode.Created, StoredProduct().ToJsonString());
        using var client = Clients.Make(fake);

        var item = Avocado(draft => draft.Calibre = null);  // null: the article covers every calibre.
        var result = await client.SyncProductAsync(item);

        Assert.Equal(ErpSyncOutcome.Created, result.Outcome);
        Assert.Same(item, result.Item);
        Assert.Equal("prd_310", result.Product!.Id);
        Assert.Null(result.Error);

        Assert.Equal(3, fake.Requests.Count);
        Assert.Equal(HttpMethod.Get, fake.Requests[0].Method);
        var lookup = Query(fake, 0);
        Assert.Equal("11049", lookup["erp_article_number"]);
        Assert.Equal("21", lookup["erp_sub_article_number"]);
        Assert.Null(lookup["sku"]);
        Assert.Null(lookup["status"]);  // Discontinued products must be found too.
        Assert.Equal("5", lookup["limit"]);

        var bySku = Query(fake, 1);
        Assert.Equal("AVO-HASS-4KG", bySku["sku"]);
        Assert.Null(bySku["erp_article_number"]);
        Assert.Null(bySku["status"]);
        Assert.Equal("5", bySku["limit"]);

        Assert.Equal(HttpMethod.Post, fake.Requests[2].Method);
        Assert.EndsWith("/products", fake.Requests[2].Uri.AbsolutePath);
        Assert.False(string.IsNullOrEmpty(fake.Requests[2].Header("Idempotency-Key")));
        var body = Body(fake, 2);
        Assert.Equal(
            new[] { "calibre", "description", "erp_article_number", "erp_sub_article_number", "organic", "origin_country", "pack_format", "produce", "sku", "unit", "variety" },
            Keys(body));
        Assert.Equal("AVO-HASS-4KG", (string?)body["sku"]);
        Assert.Equal("11049", (string?)body["erp_article_number"]);  // A string: leading zeros would survive.
        Assert.Equal("21", (string?)body["erp_sub_article_number"]);
        Assert.Null(body["calibre"]);
        Assert.Equal("PE", (string?)body["origin_country"]);
        Assert.False((bool)body["organic"]!);
    }

    [Fact]
    public async Task A_new_article_without_erp_numbers_is_found_by_sku_and_created_with_only_what_is_set()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage())
            .Json(HttpStatusCode.Created, StoredProduct().ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(new ErpProduct { Sku = "AVO-HASS-4KG", Description = "Hass avocado, 4 kg box", Produce = "avocado" });

        Assert.Equal(ErpSyncOutcome.Created, result.Outcome);
        var lookup = Query(fake, 0);
        Assert.Equal("AVO-HASS-4KG", lookup["sku"]);
        Assert.Null(lookup["erp_article_number"]);
        Assert.Equal(new[] { "description", "produce", "sku" }, Keys(Body(fake, 1)));
    }

    [Fact]
    public async Task An_article_that_differs_is_patched_with_only_the_fields_that_differ()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct(edit: p => { p["description"] = "Avocado Hass 4kg"; p["calibre"] = "16"; })))
            .Json(HttpStatusCode.OK, StoredProduct("prd_310", p => p["calibre"] = "18").ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft => draft.Unit = null));  // Null unit: leave it as it is.

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.Equal("18", result.Product!.Calibre);
        Assert.Equal(HttpMethod.Patch, fake.Requests[1].Method);
        Assert.EndsWith("/products/prd_310", fake.Requests[1].Uri.AbsolutePath);
        Assert.Equal(new[] { "calibre", "description" }, Keys(Body(fake, 1)));
        Assert.Equal("Hass avocado, 4 kg box", (string?)Body(fake, 1)["description"]);
        Assert.False(string.IsNullOrEmpty(fake.Requests[1].Header("Idempotency-Key")));
    }

    [Fact]
    public async Task With_erp_numbers_a_null_attribute_clears_the_stored_one()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct()))
            .Json(HttpStatusCode.OK, StoredProduct().ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft => draft.Variety = null));

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        var body = Body(fake, 1);
        Assert.Equal(new[] { "variety" }, Keys(body));
        Assert.Null(body["variety"]);
    }

    [Fact]
    public async Task Without_erp_numbers_a_null_attribute_leaves_the_stored_one()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage(false, StoredProduct()));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(new ErpProduct { Sku = "AVO-HASS-4KG" });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task An_article_the_erp_numbers_do_not_find_is_found_by_sku_and_given_the_numbers_with_all_five_attributes()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage())
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct(edit: p => { p["erp_article_number"] = null; p["erp_sub_article_number"] = null; })))
            .Json(HttpStatusCode.OK, StoredProduct().ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado());

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.Equal("11049", Query(fake, 0)["erp_article_number"]);
        Assert.Equal("AVO-HASS-4KG", Query(fake, 1)["sku"]);
        Assert.Equal(HttpMethod.Patch, fake.Requests[2].Method);
        Assert.EndsWith("/products/prd_310", fake.Requests[2].Uri.AbsolutePath);
        // The API refuses new ERP numbers without all five attributes in the same request.
        Assert.Equal(
            new[] { "calibre", "erp_article_number", "erp_sub_article_number", "organic", "origin_country", "pack_format", "produce", "variety" },
            Keys(Body(fake, 2)));  // Organic goes along with the five.
        Assert.Equal("11049", (string?)Body(fake, 2)["erp_article_number"]);
    }

    [Fact]
    public async Task The_sku_fallback_is_ambiguous_when_the_sku_finds_two_articles()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage())
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct("prd_310"), StoredProduct("prd_411")));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado());

        var error = Assert.IsType<AmbiguousLookupException>(result.Error);
        Assert.Equal(new[] { "prd_310", "prd_411" }, error.Ids);
        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task Strings_are_trimmed_and_a_blank_one_counts_as_null()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage(false, StoredProduct()));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft =>
        {
            draft.ErpArticleNumber = " 11049 ";
            draft.ErpSubArticleNumber = "21\n";
            draft.Sku = "  AVO-HASS-4KG ";
            draft.Description = " Hass avocado, 4 kg box ";
            draft.Unit = "   ";          // Blank: leave as it is.
            draft.OriginCountry = " PE";
        }));

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Single(fake.Requests);
        Assert.Equal("11049", Query(fake, 0)["erp_article_number"]);
        Assert.Equal("21", Query(fake, 0)["erp_sub_article_number"]);
        Assert.Equal(" 11049 ", result.Item.ErpArticleNumber);  // The item is the caller's own.
    }

    [Fact]
    public async Task A_stored_article_with_wildcard_attributes_is_read_and_synced()
    {
        var wildcards = new JsonArray("calibre", "pack_format", "origin_country");
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage(false, StoredProduct(edit: p =>
        {
            p["wildcard_attributes"] = wildcards.DeepClone();
            p["calibre"] = null;
            p["pack_format"] = null;
            p["origin_country"] = null;
        })));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft =>
        {
            draft.Calibre = null;
            draft.PackFormat = null;
            draft.OriginCountry = null;
        }));

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Equal(3, result.Product!.WildcardAttributes.Count);
        Assert.Contains(Trackberry.Model.Product.WildcardAttributesEnum.PackFormat, result.Product.WildcardAttributes);
    }

    [Fact]
    public async Task An_article_that_matches_is_left_alone_even_when_erp_numbers_differ_in_case_only()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage(false, StoredProduct(edit: p =>
        {
            p["erp_article_number"] = "11049A";
            p["produce"] = "avocado";
        })));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft =>
        {
            draft.ErpArticleNumber = "11049a";
            draft.Produce = "AVOCADO";
            draft.OriginCountry = "pe";
        }));

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Equal("prd_310", result.Product!.Id);
        Assert.Single(fake.Requests);  // Nothing was written.
    }

    [Fact]
    public async Task A_discontinued_article_is_flagged_discontinued()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct()))
            .Json(HttpStatusCode.OK, StoredProduct("prd_310", p => p["discontinued_at"] = "2026-12-05T10:00:00Z").ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft => draft.Discontinued = true));

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.NotNull(result.Product!.DiscontinuedAt);
        var body = Body(fake, 1);
        Assert.Equal(new[] { "discontinued" }, Keys(body));
        Assert.True((bool)body["discontinued"]!);
    }

    [Fact]
    public async Task A_discontinued_article_the_erp_carries_again_is_reinstated()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct(edit: p => p["discontinued_at"] = "2026-11-01T10:00:00Z")))
            .Json(HttpStatusCode.OK, StoredProduct().ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado());

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.False((bool)Body(fake, 1)["discontinued"]!);
    }

    [Fact]
    public async Task A_discontinued_article_that_is_absent_is_not_created()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage()).Json(HttpStatusCode.OK, ProductPage());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft => draft.Discontinued = true));

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Null(result.Product);
        Assert.Null(result.Error);
        Assert.Equal(2, fake.Requests.Count);  // The two lookups only: no POST.
        Assert.All(fake.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task Two_matching_articles_are_an_ambiguous_lookup_and_nothing_is_written()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage(false,
            StoredProduct("prd_310", p => p["discontinued_at"] = "2026-11-01T10:00:00Z"),
            StoredProduct("prd_411")));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft => draft.Description = "Something else"));

        Assert.Equal(ErpSyncOutcome.Failed, result.Outcome);
        Assert.Null(result.Product);
        var error = Assert.IsType<AmbiguousLookupException>(result.Error);
        Assert.Equal(new[] { "prd_310", "prd_411" }, error.Ids);
        Assert.Contains("prd_310", error.Message);
        Assert.Contains("prd_411", error.Message);
        Assert.Single(fake.Requests);
        Assert.Throws<AmbiguousLookupException>(() => { result.ThrowIfFailed(); });
    }

    [Fact]
    public async Task A_lookup_with_more_pages_is_ambiguous_too()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage(true, StoredProduct()));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado());

        var error = Assert.IsType<AmbiguousLookupException>(result.Error);
        Assert.True(error.MoreExist);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task An_item_that_cannot_be_synced_fails_before_any_request()
    {
        var fake = new FakeHandler();
        using var client = Clients.Make(fake);

        var onlyOneNumber = await client.SyncProductAsync(Avocado(draft => draft.ErpSubArticleNumber = null));
        var nothingToFindItBy = await client.SyncProductAsync(Avocado(draft => { draft.ErpArticleNumber = null; draft.ErpSubArticleNumber = " "; draft.Sku = null; }));

        Assert.Equal(ErpSyncOutcome.Failed, onlyOneNumber.Outcome);
        Assert.IsType<ErpSyncValidationException>(onlyOneNumber.Error);
        Assert.IsType<ErpSyncValidationException>(nothingToFindItBy.Error);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task Creating_an_article_without_a_sku_fails_after_the_lookup_and_sends_no_post()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft => draft.Sku = null));

        Assert.IsType<ErpSyncValidationException>(result.Error);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_create_that_says_product_exists_looks_again_and_carries_on_with_the_article_found()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage())
            .Json(HttpStatusCode.OK, ProductPage())
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "product_exists", "That SKU is product prd_310.")
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct(edit: p => p["description"] = "Old description")))
            .Json(HttpStatusCode.OK, StoredProduct().ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado());

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Post, HttpMethod.Get, HttpMethod.Patch }, fake.Requests.Select(r => r.Method).ToArray());
        Assert.Equal("AVO-HASS-4KG", Query(fake, 3)["sku"]);  // product_exists is about the SKU.
        Assert.Null(Query(fake, 3)["erp_article_number"]);
        Assert.Equal(new[] { "description" }, Keys(Body(fake, 4)));
    }

    [Fact]
    public async Task A_product_exists_error_with_nothing_to_find_is_a_failure_with_the_original_error()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage())
            .Json(HttpStatusCode.OK, ProductPage())
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "product_exists")
            .Json(HttpStatusCode.OK, ProductPage());
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado());

        Assert.Equal(ErpSyncOutcome.Failed, result.Outcome);
        var error = Assert.IsType<InvalidRequestException>(result.Error);
        Assert.Equal("product_exists", error.Code);
        Assert.Equal(4, fake.Requests.Count);
    }

    [Fact]
    public async Task A_batch_carries_on_past_a_failed_item_and_answers_in_order()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage())                                                                  // item 1: not found by the pair
            .Json(HttpStatusCode.OK, ProductPage())                                                                  // item 1: nor by SKU
            .Json(HttpStatusCode.Created, StoredProduct("prd_1").ToJsonString())                                     // item 1: created
            .Json(HttpStatusCode.OK, ProductPage())                                                                  // item 2: not found by the pair
            .Json(HttpStatusCode.OK, ProductPage())                                                                  // item 2: nor by SKU
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "erp_attributes_incomplete", "Missing variety.", "variety")  // item 2: refused
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct("prd_3")));                                    // item 3: matches
        using var client = Clients.Make(fake);

        var items = new[]
        {
            Avocado(draft => draft.Sku = "AVO-1"),
            Avocado(draft => draft.Sku = "AVO-2"),
            Avocado(),
        };
        var results = await client.SyncProductsAsync(items);

        Assert.Equal(3, results.Count);
        Assert.Equal(new[] { ErpSyncOutcome.Created, ErpSyncOutcome.Failed, ErpSyncOutcome.Unchanged }, results.Select(r => r.Outcome).ToArray());
        Assert.Same(items[0], results[0].Item);
        Assert.Same(items[1], results[1].Item);
        Assert.Same(items[2], results[2].Item);
        var error = Assert.IsType<InvalidRequestException>(results[1].Error);
        Assert.Equal("erp_attributes_incomplete", error.Code);
        Assert.Equal("variety", error.Param);
        Assert.Equal("prd_3", results[2].Product!.Id);
        Assert.Equal(7, fake.Requests.Count);
    }

    [Fact]
    public async Task A_batch_does_not_swallow_cancellation()
    {
        var fake = new FakeHandler();
        using var client = Clients.Make(fake);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SyncProductsAsync(new[] { Avocado() }, cancelled.Token));
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task A_batch_does_not_swallow_a_network_failure()
    {
        var fake = new FakeHandler().Throw(new HttpRequestException("connection refused"));
        using var client = Clients.Make(fake, configure: options => options.MaxRetries = 0);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.SyncProductsAsync(new[] { Avocado(), Avocado() }));
        Assert.Single(fake.Requests);  // The second item was never tried.
    }

    [Fact]
    public async Task A_batch_aborts_on_the_rate_limit_once_the_retries_are_spent()
    {
        var fake = new FakeHandler().Error(HttpStatusCode.TooManyRequests, "rate_limit_error", "rate_limited");
        using var client = Clients.Make(fake, configure: options => options.MaxRetries = 0);

        await Assert.ThrowsAsync<RateLimitException>(() => client.SyncProductsAsync(new[] { Avocado(), Avocado() }));
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task Runs_of_whitespace_inside_a_string_collapse_as_the_server_does()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, ProductPage(false, StoredProduct()));
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado(draft => draft.Description = "Hass   avocado,\t4 kg  box"));

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Single(fake.Requests);
    }

    // ------------------------------------------------------------------ companies

    [Fact]
    public async Task A_new_customer_is_created_with_the_customer_role_and_gets_its_aliases()
    {
        var created = StoredCompany();
        var withFirstAlias = StoredCompany(edit: c => c["aliases"] = new JsonArray("Acme Produce S.L."));
        var withBoth = StoredCompany(edit: c => c["aliases"] = new JsonArray("Acme Produce S.L.", "Acme Fruit"));
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.Created, created.ToJsonString())
            .Json(HttpStatusCode.OK, withFirstAlias.ToJsonString())
            .Json(HttpStatusCode.OK, withBoth.ToJsonString());
        using var client = Clients.Make(fake);

        var item = new ErpCompany
        {
            ErpCode = "C-1001",
            Name = "Acme Produce",
            Country = "ES",
            Aliases = new[] { "Acme Produce S.L.", "ACME PRODUCE", "Acme Fruit" },  // The middle one is the name again.
        };
        var result = await client.SyncCompanyAsync(item);

        Assert.Equal(ErpSyncOutcome.Created, result.Outcome);
        Assert.Same(item, result.Item);
        Assert.Equal(new[] { "Acme Produce S.L.", "Acme Fruit" }, result.Company!.Aliases);

        var lookup = Query(fake, 0);
        Assert.Equal("customer", lookup["role"]);
        Assert.Equal("C-1001", lookup["erp_code"]);
        Assert.Equal("5", lookup["limit"]);
        Assert.EndsWith("/companies", fake.Requests[0].Uri.AbsolutePath);

        var codeOnly = Query(fake, 1);  // Nothing with the role: is the code held by a company without it?
        Assert.Null(codeOnly["role"]);
        Assert.Equal("C-1001", codeOnly["erp_code"]);

        Assert.Equal(HttpMethod.Post, fake.Requests[2].Method);
        var body = Body(fake, 2);
        Assert.Equal(new[] { "country", "erp_code", "name", "roles" }, Keys(body));
        Assert.Equal("Acme Produce", (string?)body["name"]);
        Assert.Equal("C-1001", (string?)body["erp_code"]);
        Assert.Equal("ES", (string?)body["country"]);
        Assert.Equal(new[] { "customer" }, body["roles"]!.AsArray().Select(role => (string?)role).ToArray());

        Assert.Equal(5, fake.Requests.Count);
        Assert.EndsWith("/companies/cmp_77/aliases", fake.Requests[3].Uri.AbsolutePath);
        Assert.Equal("Acme Produce S.L.", (string?)Body(fake, 3)["name"]);
        Assert.Equal("Acme Fruit", (string?)Body(fake, 4)["name"]);
    }

    [Fact]
    public async Task Company_strings_are_trimmed_and_blank_aliases_are_dropped()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany()));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = " C-1001 ", Name = " Acme Produce ", Country = " ES ", Aliases = new[] { "  ", " acme produce " } });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Single(fake.Requests);
        Assert.Equal("C-1001", Query(fake, 0)["erp_code"]);
    }

    [Fact]
    public async Task A_supplier_is_looked_up_and_created_with_the_supplier_role()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.Created, StoredCompany(edit: c => c["roles"] = new JsonArray("supplier")).ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "S-2002", Name = "Sample Growers", Role = ErpCompanyRole.Supplier });

        Assert.Equal(ErpSyncOutcome.Created, result.Outcome);
        Assert.Equal("supplier", Query(fake, 0)["role"]);
        Assert.Equal(new[] { "erp_code", "name", "roles" }, Keys(Body(fake, 2)));  // No country: none was given.
        Assert.Equal("supplier", (string?)Body(fake, 2)["roles"]![0]);
    }

    [Fact]
    public async Task A_company_that_differs_is_patched_with_its_name_and_country_and_never_its_roles()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany(edit: c => { c["name"] = "Acme Produce SL"; c["country"] = "FR"; })))
            .Json(HttpStatusCode.OK, StoredCompany().ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce", Country = "es" });

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.Equal(HttpMethod.Patch, fake.Requests[1].Method);
        Assert.EndsWith("/companies/cmp_77", fake.Requests[1].Uri.AbsolutePath);
        var body = Body(fake, 1);
        Assert.Equal(new[] { "country", "name" }, Keys(body));
        Assert.Equal("Acme Produce", (string?)body["name"]);
        Assert.Equal("es", (string?)body["country"]);
        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task A_company_that_matches_is_left_alone()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany(edit: c => c["aliases"] = new JsonArray("Acme Produce S.L."))));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany
        {
            ErpCode = "C-1001",
            Name = "Acme Produce",
            Country = "es",                                              // Case aside.
            Aliases = new[] { "ACME PRODUCE SL", "acme-produce" },       // Both already known once lower-cased and stripped.
        });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Equal("cmp_77", result.Company!.Id);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_missing_alias_is_added_and_counts_as_an_update()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany()))
            .Json(HttpStatusCode.OK, StoredCompany(edit: c => c["aliases"] = new JsonArray("Acme Fruit")).ToJsonString());
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce", Aliases = new[] { "Acme Fruit" } });

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.Equal(new[] { "Acme Fruit" }, result.Company!.Aliases);
        Assert.Equal(2, fake.Requests.Count);
        Assert.Equal(HttpMethod.Post, fake.Requests[1].Method);
        Assert.EndsWith("/companies/cmp_77/aliases", fake.Requests[1].Uri.AbsolutePath);
    }

    [Fact]
    public async Task An_erp_code_that_differs_in_case_only_is_no_difference_and_sends_no_patch()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany(edit: c => c["erp_code"] = "c-1001")));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001" });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_company_matched_by_one_of_its_other_erp_codes_is_the_company()
    {
        // The spec's example company holds S-1042 (default) and S-1043: the lookup matches any of them.
        var fake = new FakeHandler().Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany()));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "S-1043", Name = "Acme Produce" });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Equal("S-1043", Query(fake, 0)["erp_code"]);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_code_held_by_a_company_without_the_role_fails_the_item_and_writes_nothing()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany("cmp_41", c => c["roles"] = new JsonArray("supplier"))));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce", Aliases = new[] { "Acme Fruit" } });

        Assert.Equal(ErpSyncOutcome.Failed, result.Outcome);
        var error = Assert.IsType<ErpSyncConflictException>(result.Error);
        Assert.Equal("cmp_41", error.CompanyId);
        Assert.Contains("cmp_41", error.Message);
        Assert.Equal(2, fake.Requests.Count);
        Assert.Equal("customer", Query(fake, 0)["role"]);
        Assert.Null(Query(fake, 1)["role"]);
        Assert.All(fake.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task An_alias_in_another_case_or_with_a_combining_tilde_is_the_same_alias_and_is_not_sent()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany(edit: c => c["aliases"] = new JsonArray("Peña Example Fruit"))));
        using var client = Clients.Make(fake);

        // Upper case, and the ñ written as n plus a combining tilde.
        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Aliases = new[] { "PEN\u0303A EXAMPLE FRUIT", "peña example fruit" } });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task An_alias_the_server_answers_without_adding_is_no_change()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany()))
            .Json(HttpStatusCode.OK, StoredCompany().ToJsonString());  // "Acme Produce Sociedad Limitada" folds into the name: aliases are still empty.
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Aliases = new[] { "Acme Produce Sociedad Limitada" } });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Equal(2, fake.Requests.Count);
        Assert.Equal(HttpMethod.Post, fake.Requests[1].Method);
    }

    [Fact]
    public async Task A_create_that_says_company_exists_and_a_code_held_without_the_role_is_a_conflict()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.OK, CompanyPage())
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "company_exists", "That name is company cmp_9.")
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany("cmp_41", c => c["roles"] = new JsonArray("supplier"))));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce" });

        Assert.Equal("cmp_41", Assert.IsType<ErpSyncConflictException>(result.Error).CompanyId);
        Assert.Null(Query(fake, 4)["role"]);
        Assert.Equal(5, fake.Requests.Count);
    }

    [Fact]
    public async Task A_failed_patch_leaves_the_result_carrying_the_company_found()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany(edit: c => c["name"] = "Old Name")))
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "company_exists", "That name is company cmp_9.");
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce" });

        Assert.Equal(ErpSyncOutcome.Failed, result.Outcome);
        Assert.Equal("cmp_77", result.Company!.Id);
        Assert.IsType<InvalidRequestException>(result.Error);
    }

    [Fact]
    public async Task A_failed_product_patch_leaves_the_result_carrying_the_product_found()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, ProductPage(false, StoredProduct(edit: p => p["description"] = "Old")))
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "duplicate_erp_number", "Another product has that pair.");
        using var client = Clients.Make(fake);

        var result = await client.SyncProductAsync(Avocado());

        Assert.Equal(ErpSyncOutcome.Failed, result.Outcome);
        Assert.Equal("prd_310", result.Product!.Id);
        Assert.Equal("duplicate_erp_number", Assert.IsType<InvalidRequestException>(result.Error).Code);
    }

    [Fact]
    public async Task A_batch_aborts_on_a_bad_token_and_returns_nothing()
    {
        var fake = new FakeHandler().Error(HttpStatusCode.Unauthorized, "authentication_error", "invalid_token");
        using var client = Clients.Make(fake);

        await Assert.ThrowsAsync<AuthenticationException>(() => client.SyncProductsAsync(new[] { Avocado(), Avocado() }));
        Assert.Single(fake.Requests);  // The second item was never tried.
    }

    [Fact]
    public async Task A_batch_aborts_on_a_missing_scope_and_on_a_server_failure()
    {
        var forbidden = new FakeHandler().Error(HttpStatusCode.Forbidden, "permission_error", "insufficient_scope");
        using (var client = Clients.Make(forbidden))
            await Assert.ThrowsAsync<PermissionException>(() => client.SyncCompaniesAsync(new[] { new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce" }, new ErpCompany { ErpCode = "C-1002", Name = "Acme Fruit" } }));
        Assert.Single(forbidden.Requests);

        var broken = new FakeHandler().Error(HttpStatusCode.InternalServerError, "api_error", "internal_error");
        using (var client = Clients.Make(broken))
            await Assert.ThrowsAsync<TrackberryException>(() => client.SyncProductsAsync(new[] { Avocado(), Avocado() }));
        Assert.Single(broken.Requests);
    }

    [Fact]
    public async Task Two_companies_with_the_erp_code_are_an_ambiguous_lookup_and_nothing_is_written()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany("cmp_77"), StoredCompany("cmp_78")));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce", Aliases = new[] { "Acme Fruit" } });

        Assert.Equal(ErpSyncOutcome.Failed, result.Outcome);
        Assert.Null(result.Company);
        var error = Assert.IsType<AmbiguousLookupException>(result.Error);
        Assert.Equal(new[] { "cmp_77", "cmp_78" }, error.Ids);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_company_that_cannot_be_synced_fails_before_or_after_the_lookup_without_a_write()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, CompanyPage()).Json(HttpStatusCode.OK, CompanyPage());
        using var client = Clients.Make(fake);

        var blankCode = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "  ", Name = "Acme Produce" });
        var noName = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001" });

        Assert.IsType<ErpSyncValidationException>(blankCode.Error);
        Assert.IsType<ErpSyncValidationException>(noName.Error);
        Assert.Equal(2, fake.Requests.Count);  // Only the second one got as far as the lookups (by role, then by code).
    }

    [Fact]
    public async Task A_create_that_says_company_exists_looks_again_and_carries_on_with_the_company_found()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.OK, CompanyPage())
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "company_exists", "That name is company cmp_77.")
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany()));
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce", Country = "ES" });

        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Equal("cmp_77", result.Company!.Id);
        Assert.Equal(4, fake.Requests.Count);
        Assert.Equal("customer", Query(fake, 3)["role"]);
    }

    [Fact]
    public async Task An_alias_that_cannot_be_added_fails_the_item_but_the_result_still_carries_the_company()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.OK, CompanyPage())
            .Json(HttpStatusCode.Created, StoredCompany().ToJsonString())
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "alias_taken", "That spelling belongs to cmp_9.", "name");
        using var client = Clients.Make(fake);

        var result = await client.SyncCompanyAsync(new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce", Aliases = new[] { "Acme Fruit" } });

        Assert.Equal(ErpSyncOutcome.Failed, result.Outcome);
        Assert.Equal("cmp_77", result.Company!.Id);
        var error = Assert.IsType<InvalidRequestException>(result.Error);
        Assert.Equal("alias_taken", error.Code);
    }

    [Fact]
    public async Task A_company_batch_carries_on_past_a_failed_item()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, CompanyPage())                                                              // item 1: none with the role
            .Json(HttpStatusCode.OK, CompanyPage())                                                              // item 1: none with the code at all
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "invalid_parameter", "Bad country.", "country")  // item 1: refused
            .Json(HttpStatusCode.OK, CompanyPage(false, StoredCompany("cmp_78")));                               // item 2: matches
        using var client = Clients.Make(fake);

        var results = await client.SyncCompaniesAsync(new[]
        {
            new ErpCompany { ErpCode = "C-1000", Name = "Acme Fruit", Country = "Spain" },
            new ErpCompany { ErpCode = "C-1001", Name = "Acme Produce" },
        });

        Assert.Equal(new[] { ErpSyncOutcome.Failed, ErpSyncOutcome.Unchanged }, results.Select(r => r.Outcome).ToArray());
        Assert.Equal("country", Assert.IsType<InvalidRequestException>(results[0].Error).Param);
        Assert.Equal("cmp_78", results[1].Company!.Id);
    }
}
