using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Trackberry.Api;
using Trackberry.Client;
using Trackberry.Model;

namespace Trackberry
{
    /// <summary>
    /// The logic of the ERP sync helpers (<c>SyncProductAsync</c>, <c>SyncCompanyAsync</c> and their batch
    /// forms on <see cref="TrackberryClient"/>), over the generated clients so every call gets the
    /// client's retries, idempotency keys and typed errors.
    /// </summary>
    internal static class ErpSync
    {
        // More than the 2 needed to see an ambiguity, so the error can name the ids.
        private const int LookupLimit = 5;

        private const string ProductExists = "product_exists";
        private const string CompanyExists = "company_exists";

        // ---------------------------------------------------------------- batch

        internal static async Task<IReadOnlyList<ProductSyncResult>> SyncProductsAsync(IProductsAndOrdersApi api, IEnumerable<ErpProduct> items, CancellationToken cancellationToken)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var results = new List<ProductSyncResult>();
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await SyncProductAsync(api, item, cancellationToken).ConfigureAwait(false));
            }
            return results;
        }

        internal static async Task<IReadOnlyList<CompanySyncResult>> SyncCompaniesAsync(ICompaniesApi api, IEnumerable<ErpCompany> items, CancellationToken cancellationToken)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            var results = new List<CompanySyncResult>();
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await SyncCompanyAsync(api, item, cancellationToken).ConfigureAwait(false));
            }
            return results;
        }

        // ---------------------------------------------------------------- products

        /// <summary>Syncs one article. The API's own errors and the local ones become a Failed result; cancellation and everything else propagate.</summary>
        internal static async Task<ProductSyncResult> SyncProductAsync(IProductsAndOrdersApi api, ErpProduct item, CancellationToken cancellationToken)
        {
            if (item == null)
                throw new ArgumentNullException(nameof(item));
            var known = new Known<Product>();
            try
            {
                var result = await SyncProductCoreAsync(api, Clean(item), known, cancellationToken).ConfigureAwait(false);
                // The result carries the item as the caller gave it, not the trimmed copy.
                return new ProductSyncResult(result.Outcome, item, result.Product, result.Error);
            }
            catch (TrackberryException error) when (IsAboutTheItem(error))
            {
                return new ProductSyncResult(ErpSyncOutcome.Failed, item, known.Value, error);
            }
            catch (ErpSyncException error)
            {
                return new ProductSyncResult(ErpSyncOutcome.Failed, item, known.Value, error);
            }
        }

        /// <summary>The record a failed item had reached before it failed, for the result to carry.</summary>
        private sealed class Known<T>
            where T : class
        {
            internal T? Value { get; set; }
        }

        /// <summary>
        /// True for the API's errors about this one item (400, 404, 409, 422 and the like), which a batch records and
        /// carries on past. Not for a bad token (401), a missing scope (403), the rate limit once the retries are spent
        /// (429) or a server failure (5xx): those would fail every item, so they propagate and abort the batch.
        /// </summary>
        private static bool IsAboutTheItem(TrackberryException error) =>
            !(error is AuthenticationException || error is PermissionException || error is RateLimitException)
            && (int)error.StatusCode >= 400 && (int)error.StatusCode < 500;

        private static readonly Regex WhitespaceRun = new Regex(@"\s+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Trims a string, collapses each run of whitespace inside it to one space (the server does too) and turns a whitespace-only one into null.</summary>
        private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : WhitespaceRun.Replace(value!.Trim(), " ");

        private static ErpProduct Clean(ErpProduct item) => new ErpProduct
        {
            Sku = Trimmed(item.Sku),
            Description = Trimmed(item.Description),
            Unit = Trimmed(item.Unit),
            ErpArticleNumber = Trimmed(item.ErpArticleNumber),
            ErpSubArticleNumber = Trimmed(item.ErpSubArticleNumber),
            Produce = Trimmed(item.Produce),
            Variety = Trimmed(item.Variety),
            Calibre = Trimmed(item.Calibre),
            PackFormat = Trimmed(item.PackFormat),
            OriginCountry = Trimmed(item.OriginCountry),
            Organic = item.Organic,
            Discontinued = item.Discontinued,
        };

        private static ErpCompany Clean(ErpCompany item) => new ErpCompany
        {
            ErpCode = Trimmed(item.ErpCode) ?? string.Empty,
            Name = Trimmed(item.Name),
            Country = Trimmed(item.Country),
            Aliases = (item.Aliases ?? Array.Empty<string>()).Select(Trimmed).Where(alias => alias != null).Select(alias => alias!).ToList(),
            Role = item.Role,
        };

        private static async Task<ProductSyncResult> SyncProductCoreAsync(IProductsAndOrdersApi api, ErpProduct item, Known<Product> known, CancellationToken cancellationToken)
        {
            // 1. Validate locally (the item is trimmed already: blank is null).
            var hasArticle = item.ErpArticleNumber != null;
            var hasSub = item.ErpSubArticleNumber != null;
            if (hasArticle != hasSub)
                throw new ErpSyncValidationException("ErpArticleNumber and ErpSubArticleNumber go together: give both or neither.");
            var hasPair = hasArticle && hasSub;
            var sku = item.Sku;
            if (!hasPair && sku == null)
                throw new ErpSyncValidationException("An article needs both ERP numbers or a SKU to be found by.");

            // 2. Look it up (no status filter: a discontinued product must be found too): by the ERP pair
            // when there is one, and when that finds nothing, by SKU, since an article the catalogue
            // already has may not carry the ERP numbers yet.
            var found = await FindOneProductAsync(api, item, hasPair, sku, cancellationToken).ConfigureAwait(false);
            if (found == null && hasPair && sku != null)
                found = await FindOneProductAsync(api, item, false, sku, cancellationToken).ConfigureAwait(false);
            known.Value = found;

            // 3. Absent.
            if (found == null)
            {
                if (item.Discontinued)
                    return new ProductSyncResult(ErpSyncOutcome.Unchanged, item, null, null);
                if (sku == null)
                    throw new ErpSyncValidationException("Creating an article needs a SKU.");

                try
                {
                    var createdResponse = await api.CreateProductAsync(BuildCreate(item, hasPair, sku), cancellationToken: cancellationToken).ConfigureAwait(false);
                    var created = createdResponse.Created()
                        ?? throw new InvalidOperationException($"create_product answered {(int)createdResponse.StatusCode} with no product.");
                    return new ProductSyncResult(ErpSyncOutcome.Created, item, created, null);
                }
                catch (InvalidRequestException exists) when (exists.Code == ProductExists)
                {
                    // The SKU is taken: another run, or a person, was first. Look once more, by SKU,
                    // which is what product_exists is about.
                    var again = await FindProductsAsync(api, item, false, sku, cancellationToken).ConfigureAwait(false);
                    if (again.Data.Count != 1 || again.HasMore)
                        throw;
                    known.Value = again.Data[0];
                    return await UpdateProductAsync(api, item, again.Data[0], hasPair, cancellationToken).ConfigureAwait(false);
                }
            }

            // 4. Present.
            return await UpdateProductAsync(api, item, found, hasPair, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The one product the key finds, null when none, and an <see cref="AmbiguousLookupException"/> when more.</summary>
        private static async Task<Product?> FindOneProductAsync(IProductsAndOrdersApi api, ErpProduct item, bool byPair, string? sku, CancellationToken cancellationToken)
        {
            var page = await FindProductsAsync(api, item, byPair, sku, cancellationToken).ConfigureAwait(false);
            if (page.Data.Count > 1 || page.HasMore)
                throw Ambiguous("products", byPair ? "that ERP article and sub-article number" : "that SKU", page.Data.Select(p => p.Id).ToList(), page.HasMore);
            return page.Data.Count == 0 ? null : page.Data[0];
        }

        private static async Task<ProductList> FindProductsAsync(IProductsAndOrdersApi api, ErpProduct item, bool hasPair, string? sku, CancellationToken cancellationToken)
        {
            var response = hasPair
                ? await api.ListProductsAsync(
                    erpArticleNumber: new Option<string>(item.ErpArticleNumber!),
                    erpSubArticleNumber: new Option<string>(item.ErpSubArticleNumber!),
                    limit: new Option<int>(LookupLimit),
                    cancellationToken: cancellationToken).ConfigureAwait(false)
                : await api.ListProductsAsync(
                    sku: new Option<string>(sku!),
                    limit: new Option<int>(LookupLimit),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            var page = response.Ok()
                ?? throw new InvalidOperationException($"list_products answered {(int)response.StatusCode} with no list.");
            page.Data ??= new List<Product>();
            return page;
        }

        private static CreateProductRequest BuildCreate(ErpProduct item, bool hasPair, string sku)
        {
            Option<string?> Text(string? value) => new Option<string?>(value);
            Option<string?> TextIfSet(string? value) => value == null ? default : new Option<string?>(value);

            if (hasPair)
            {
                // The API wants all five attributes, null where the product covers every value.
                return new CreateProductRequest(
                    sku,
                    description: TextIfSet(item.Description),
                    unit: TextIfSet(item.Unit),
                    erpArticleNumber: new Option<CreateProductRequestErpArticleNumber?>(new CreateProductRequestErpArticleNumber(new Option<string?>(item.ErpArticleNumber), default)),
                    erpSubArticleNumber: new Option<CreateProductRequestErpSubArticleNumber?>(new CreateProductRequestErpSubArticleNumber(new Option<string?>(item.ErpSubArticleNumber), default)),
                    produce: Text(item.Produce),
                    variety: Text(item.Variety),
                    calibre: Text(item.Calibre),
                    packFormat: Text(item.PackFormat),
                    originCountry: Text(item.OriginCountry),
                    organic: new Option<bool?>(item.Organic));
            }

            return new CreateProductRequest(
                sku,
                description: TextIfSet(item.Description),
                unit: TextIfSet(item.Unit),
                produce: TextIfSet(item.Produce),
                variety: TextIfSet(item.Variety),
                calibre: TextIfSet(item.Calibre),
                packFormat: TextIfSet(item.PackFormat),
                originCountry: TextIfSet(item.OriginCountry),
                organic: item.Organic.HasValue ? new Option<bool?>(item.Organic) : default);
        }

        /// <summary>Sends a PATCH with only what differs, or nothing when nothing does.</summary>
        private static async Task<ProductSyncResult> UpdateProductAsync(IProductsAndOrdersApi api, ErpProduct item, Product current, bool hasPair, CancellationToken cancellationToken)
        {
            Option<string?> sku = default, description = default, unit = default;
            Option<UpdateProductRequestErpArticleNumber?> article = default;
            Option<UpdateProductRequestErpSubArticleNumber?> subArticle = default;
            Option<string?> produce = default, variety = default, calibre = default, packFormat = default, originCountry = default;
            Option<bool?> organic = default, discontinued = default;
            var changed = false;

            // Null in the input leaves these as they are.
            if (item.Sku != null && !string.IsNullOrWhiteSpace(item.Sku) && !string.Equals(item.Sku, current.Sku, StringComparison.Ordinal))
            {
                sku = new Option<string?>(item.Sku);
                changed = true;
            }
            if (item.Description != null && !string.Equals(item.Description, current.Description, StringComparison.Ordinal))
            {
                description = new Option<string?>(item.Description);
                changed = true;
            }
            if (item.Unit != null && !string.Equals(item.Unit, current.Unit, StringComparison.Ordinal))
            {
                unit = new Option<string?>(item.Unit);
                changed = true;
            }

            // The API stores ERP numbers normalized, so a different case alone is no difference.
            var numbersChanged = false;
            if (hasPair)
            {
                if (!string.Equals(item.ErpArticleNumber, current.ErpArticleNumber, StringComparison.OrdinalIgnoreCase))
                {
                    article = new Option<UpdateProductRequestErpArticleNumber?>(new UpdateProductRequestErpArticleNumber(new Option<string?>(item.ErpArticleNumber), default));
                    numbersChanged = true;
                }
                if (!string.Equals(item.ErpSubArticleNumber, current.ErpSubArticleNumber, StringComparison.OrdinalIgnoreCase))
                {
                    subArticle = new Option<UpdateProductRequestErpSubArticleNumber?>(new UpdateProductRequestErpSubArticleNumber(new Option<string?>(item.ErpSubArticleNumber), default));
                    numbersChanged = true;
                }
                changed |= numbersChanged;
            }

            // With ERP numbers the attributes are the ERP's word (null clears the stored one); without, null leaves it.
            // Giving numbers to a product that had none needs all five attributes in the same request, so they all go
            // along whenever the numbers change.
            var attributes = hasPair;
            if (AttributeDiffers(attributes, numbersChanged, item.Produce, current.Produce, ignoreCase: true))
            {
                produce = new Option<string?>(item.Produce);
                changed = true;
            }
            if (AttributeDiffers(attributes, numbersChanged, item.Variety, current.Variety, ignoreCase: false))
            {
                variety = new Option<string?>(item.Variety);
                changed = true;
            }
            if (AttributeDiffers(attributes, numbersChanged, item.Calibre, current.Calibre, ignoreCase: false))
            {
                calibre = new Option<string?>(item.Calibre);
                changed = true;
            }
            if (AttributeDiffers(attributes, numbersChanged, item.PackFormat, current.PackFormat, ignoreCase: false))
            {
                packFormat = new Option<string?>(item.PackFormat);
                changed = true;
            }
            if (AttributeDiffers(attributes, numbersChanged, item.OriginCountry, current.OriginCountry, ignoreCase: true))
            {
                originCountry = new Option<string?>(item.OriginCountry);
                changed = true;
            }
            // Organic is not one of the five, but it goes along when the numbers change.
            if ((attributes && numbersChanged) || ((attributes || item.Organic != null) && item.Organic != current.Organic))
            {
                organic = new Option<bool?>(item.Organic);
                changed = true;
            }

            if (item.Discontinued && current.DiscontinuedAt == null)
            {
                discontinued = new Option<bool?>(true);
                changed = true;
            }
            else if (!item.Discontinued && current.DiscontinuedAt != null)
            {
                discontinued = new Option<bool?>(false);
                changed = true;
            }

            if (!changed)
                return new ProductSyncResult(ErpSyncOutcome.Unchanged, item, current, null);

            var request = new UpdateProductRequest(sku, description, unit, article, subArticle, produce, variety, calibre, packFormat, originCountry, organic, discontinued);
            var response = await api.UpdateProductAsync(current.Id, request, cancellationToken: cancellationToken).ConfigureAwait(false);
            var updated = response.Ok()
                ?? throw new InvalidOperationException($"update_product answered {(int)response.StatusCode} with no product.");
            return new ProductSyncResult(ErpSyncOutcome.Updated, item, updated, null);
        }

        private static bool AttributeDiffers(bool authoritative, bool numbersChanged, string? wanted, string? stored, bool ignoreCase)
        {
            if (!authoritative && wanted == null)
                return false;
            if (numbersChanged)
                return true;
            return !string.Equals(wanted, stored, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        // ---------------------------------------------------------------- companies

        /// <summary>Syncs one company. The API's errors about the item and the local ones become a Failed result; cancellation, a bad token, the rate limit, transport failures and everything else propagate.</summary>
        internal static async Task<CompanySyncResult> SyncCompanyAsync(ICompaniesApi api, ErpCompany item, CancellationToken cancellationToken)
        {
            if (item == null)
                throw new ArgumentNullException(nameof(item));
            var known = new Known<Company>();
            try
            {
                var result = await SyncCompanyCoreAsync(api, Clean(item), known, cancellationToken).ConfigureAwait(false);
                // The result carries the item as the caller gave it, not the trimmed copy.
                return new CompanySyncResult(result.Outcome, item, result.Company, result.Error);
            }
            catch (TrackberryException error) when (IsAboutTheItem(error))
            {
                // The company, when the item got as far as finding, creating or changing it, rides along.
                return new CompanySyncResult(ErpSyncOutcome.Failed, item, known.Value, error);
            }
            catch (ErpSyncException error)
            {
                return new CompanySyncResult(ErpSyncOutcome.Failed, item, known.Value, error);
            }
        }

        private static async Task<CompanySyncResult> SyncCompanyCoreAsync(ICompaniesApi api, ErpCompany item, Known<Company> known, CancellationToken cancellationToken)
        {
            // 1. Validate locally.
            if (string.IsNullOrWhiteSpace(item.ErpCode))
                throw new ErpSyncValidationException("An ERP code is needed to find the company.");

            // 2. Look it up by role and ERP code. The API keeps an ERP code unique, so more than one match should
            // not happen; if it does, it is an error and never a guess.
            var found = await FindOneCompanyAsync(api, item, true, cancellationToken).ConfigureAwait(false);
            if (found == null)
            {
                // The role lookup leaves out the organization's own companies and those with other roles, but the
                // code is unique across all of them: a company that holds it is not ours to create or change.
                var other = await FindOneCompanyAsync(api, item, false, cancellationToken).ConfigureAwait(false);
                if (other != null)
                    throw Conflict(item, other);
            }

            Company company;
            var outcome = ErpSyncOutcome.Unchanged;
            if (found == null)
            {
                // 3. Absent.
                if (string.IsNullOrWhiteSpace(item.Name))
                    throw new ErpSyncValidationException("Creating a company needs a name.");
                try
                {
                    var createdResponse = await api.CreateCompanyAsync(BuildCreateCompany(item), cancellationToken: cancellationToken).ConfigureAwait(false);
                    company = createdResponse.Created()
                        ?? throw new InvalidOperationException($"create_company answered {(int)createdResponse.StatusCode} with no company.");
                    outcome = ErpSyncOutcome.Created;
                }
                catch (InvalidRequestException exists) when (exists.Code == CompanyExists)
                {
                    // company_exists is about the name or an alias, not the code: a company Trackberry knows from
                    // documents has no ERP code yet. Look once more by role and code; if that finds nothing, the
                    // original error stands (its message names the company).
                    var again = await FindOneCompanyAsync(api, item, true, cancellationToken).ConfigureAwait(false);
                    if (again == null)
                    {
                        // As in the main lookup: a hit without the role is a conflict, none is the original error.
                        var other = await FindOneCompanyAsync(api, item, false, cancellationToken).ConfigureAwait(false);
                        if (other != null)
                            throw Conflict(item, other);
                        throw;
                    }
                    known.Value = again;
                    (company, outcome) = await UpdateCompanyAsync(api, item, again, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                // 4. Present.
                known.Value = found;
                (company, outcome) = await UpdateCompanyAsync(api, item, found, cancellationToken).ConfigureAwait(false);
            }
            known.Value = company;

            // 5. Aliases: add only, never remove. An alias counts as a change only when the company comes back with
            // more aliases: the server folds legal-form spellings and answers 200 with nothing added.
            var seen = new HashSet<string>(StringComparer.Ordinal) { NormalizeAlias(company.Name) };
            foreach (var alias in company.Aliases ?? new List<string>())
                seen.Add(NormalizeAlias(alias));

            foreach (var alias in item.Aliases ?? Array.Empty<string>())
            {
                var key = alias == null ? string.Empty : NormalizeAlias(alias);
                if (key.Length == 0 || !seen.Add(key))
                    continue;
                var before = company.Aliases?.Count ?? 0;
                var response = await api.AddCompanyAliasAsync(company.Id, new AddCompanyAliasRequest(alias!), cancellationToken: cancellationToken).ConfigureAwait(false);
                company = response.Ok()
                    ?? throw new InvalidOperationException($"add_company_alias answered {(int)response.StatusCode} with no company.");
                known.Value = company;
                if ((company.Aliases?.Count ?? 0) > before && outcome == ErpSyncOutcome.Unchanged)
                    outcome = ErpSyncOutcome.Updated;
            }

            return new CompanySyncResult(outcome, item, company, null);
        }

        /// <summary>The one company the lookup finds, null when none, an <see cref="AmbiguousLookupException"/> when more.</summary>
        private static async Task<Company?> FindOneCompanyAsync(ICompaniesApi api, ErpCompany item, bool withRole, CancellationToken cancellationToken)
        {
            var page = await FindCompaniesAsync(api, item, withRole, cancellationToken).ConfigureAwait(false);
            if (page.Data.Count > 1 || page.HasMore)
                throw Ambiguous("companies", withRole ? $"ERP code {item.ErpCode} as a {RoleName(item.Role)}" : $"ERP code {item.ErpCode}", page.Data.Select(c => c.Id).ToList(), page.HasMore);
            return page.Data.Count == 0 ? null : page.Data[0];
        }

        private static async Task<CompanyList> FindCompaniesAsync(ICompaniesApi api, ErpCompany item, bool withRole, CancellationToken cancellationToken)
        {
            var response = await api.ListCompaniesAsync(
                role: withRole ? new Option<string>(RoleName(item.Role)) : default,
                erpCode: new Option<string>(item.ErpCode),
                limit: new Option<int>(LookupLimit),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            var page = response.Ok()
                ?? throw new InvalidOperationException($"list_companies answered {(int)response.StatusCode} with no list.");
            page.Data ??= new List<Company>();
            return page;
        }

        private static CreateCompanyRequest BuildCreateCompany(ErpCompany item) =>
            new CreateCompanyRequest(
                item.Name!,
                roles: new Option<List<CreateCompanyRequest.RolesEnum>?>(new List<CreateCompanyRequest.RolesEnum> { CreateRole(item.Role) }),
                country: item.Country == null ? default : new Option<string?>(item.Country),
                erpCode: new Option<string?>(item.ErpCode));

        /// <summary>
        /// Sends a PATCH with only what differs, or nothing. Never <c>roles</c> (it replaces the whole list) and never
        /// <c>erp_code</c> (the lookup ignores case and the server keeps the stored spelling, so a case-only
        /// difference is no difference).
        /// </summary>
        private static async Task<(Company Company, ErpSyncOutcome Outcome)> UpdateCompanyAsync(ICompaniesApi api, ErpCompany item, Company current, CancellationToken cancellationToken)
        {
            Option<string?> name = default, country = default;
            var changed = false;

            if (!string.IsNullOrWhiteSpace(item.Name) && !string.Equals(item.Name, current.Name, StringComparison.Ordinal))
            {
                name = new Option<string?>(item.Name);
                changed = true;
            }
            if (item.Country != null && !string.Equals(item.Country, current.Country, StringComparison.OrdinalIgnoreCase))
            {
                country = new Option<string?>(item.Country);
                changed = true;
            }

            if (!changed)
                return (current, ErpSyncOutcome.Unchanged);

            var response = await api.UpdateCompanyAsync(current.Id, new UpdateCompanyRequest(name: name, country: country), cancellationToken: cancellationToken).ConfigureAwait(false);
            var updated = response.Ok()
                ?? throw new InvalidOperationException($"update_company answered {(int)response.StatusCode} with no company.");
            return (updated, ErpSyncOutcome.Updated);
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>Lower-cases and keeps only letters and digits, the way aliases are compared.</summary>
        internal static string NormalizeAlias(string value)
        {
            // Composed form first, so "Peña" typed with a combining tilde equals the single-character one.
            value = value.Normalize(NormalizationForm.FormC);
            var builder = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                if (char.IsLetterOrDigit(c))
                    builder.Append(char.ToLowerInvariant(c));
            }
            return builder.ToString();
        }

        private static string RoleName(ErpCompanyRole role) => role switch
        {
            ErpCompanyRole.Customer => "customer",
            ErpCompanyRole.Supplier => "supplier",
            ErpCompanyRole.Forwarder => "forwarder",
            _ => throw new ErpSyncValidationException($"Unknown role {role}."),
        };

        private static CreateCompanyRequest.RolesEnum CreateRole(ErpCompanyRole role) => role switch
        {
            ErpCompanyRole.Customer => CreateCompanyRequest.RolesEnum.Customer,
            ErpCompanyRole.Supplier => CreateCompanyRequest.RolesEnum.Supplier,
            ErpCompanyRole.Forwarder => CreateCompanyRequest.RolesEnum.Forwarder,
            _ => throw new ErpSyncValidationException($"Unknown role {role}."),
        };

        private static ErpSyncConflictException Conflict(ErpCompany item, Company other) =>
            new ErpSyncConflictException(
                $"The ERP code {item.ErpCode} belongs to company {other.Id}, which is not a {RoleName(item.Role)} (or is the organization's own company). Nothing was changed.",
                other.Id);

        private static AmbiguousLookupException Ambiguous(string what, string key, IReadOnlyList<string> ids, bool moreExist)
        {
            var named = string.Join(", ", ids);
            var more = moreExist && ids.Count > 1 ? " (and more)" : moreExist ? " (and at least one more)" : string.Empty;
            return new AmbiguousLookupException($"More than one of the {what} has {key}: {named}{more}. Nothing was changed; resolve it in Trackberry or give a more specific key.", ids, moreExist);
        }
    }
}
