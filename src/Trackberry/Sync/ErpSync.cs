using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
            try
            {
                var result = await SyncProductCoreAsync(api, Clean(item), cancellationToken).ConfigureAwait(false);
                // The result carries the item as the caller gave it, not the trimmed copy.
                return new ProductSyncResult(result.Outcome, item, result.Product, result.Error);
            }
            catch (TrackberryException error)
            {
                return new ProductSyncResult(ErpSyncOutcome.Failed, item, null, error);
            }
            catch (ErpSyncException error)
            {
                return new ProductSyncResult(ErpSyncOutcome.Failed, item, null, error);
            }
        }

        /// <summary>Trims every string and turns a whitespace-only one into null.</summary>
        private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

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
            ErpCode = item.ErpCode?.Trim() ?? string.Empty,
            Name = Trimmed(item.Name),
            Country = Trimmed(item.Country),
            Aliases = (item.Aliases ?? Array.Empty<string>()).Select(Trimmed).Where(alias => alias != null).Select(alias => alias!).ToList(),
            Role = item.Role,
        };

        private static async Task<ProductSyncResult> SyncProductCoreAsync(IProductsAndOrdersApi api, ErpProduct item, CancellationToken cancellationToken)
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
                    // A retried POST whose first attempt landed, or another run was first: look once more.
                    // product_exists is about the SKU, so that is the key to look by.
                    var again = await FindProductsAsync(api, item, false, sku, cancellationToken).ConfigureAwait(false);
                    if (again.Data.Count != 1 || again.HasMore)
                        throw;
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
            if ((attributes || item.Organic != null) && item.Organic != current.Organic)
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

        /// <summary>Syncs one company. The API's own errors and the local ones become a Failed result; cancellation and everything else propagate.</summary>
        internal static async Task<CompanySyncResult> SyncCompanyAsync(ICompaniesApi api, ErpCompany item, CancellationToken cancellationToken)
        {
            if (item == null)
                throw new ArgumentNullException(nameof(item));
            try
            {
                var result = await SyncCompanyCoreAsync(api, Clean(item), cancellationToken).ConfigureAwait(false);
                // The result carries the item as the caller gave it, not the trimmed copy.
                return new CompanySyncResult(result.Outcome, item, result.Company, result.Error);
            }
            catch (TrackberryException error)
            {
                return new CompanySyncResult(ErpSyncOutcome.Failed, item, null, error);
            }
            catch (ErpSyncException error)
            {
                return new CompanySyncResult(ErpSyncOutcome.Failed, item, null, error);
            }
        }

        private static async Task<CompanySyncResult> SyncCompanyCoreAsync(ICompaniesApi api, ErpCompany item, CancellationToken cancellationToken)
        {
            // 1. Validate locally.
            if (string.IsNullOrWhiteSpace(item.ErpCode))
                throw new ErpSyncValidationException("An ERP code is needed to find the company.");

            // 2. Look it up. The API keeps an ERP code unique, so more than one match should not happen; if it
            // does, it is an error and never a guess.
            var found = await FindCompaniesAsync(api, item, cancellationToken).ConfigureAwait(false);
            if (found.Data.Count > 1 || found.HasMore)
                throw Ambiguous("companies", $"ERP code {item.ErpCode} as a {RoleName(item.Role)}", found.Data.Select(c => c.Id).ToList(), found.HasMore);

            Company company;
            var outcome = ErpSyncOutcome.Unchanged;
            if (found.Data.Count == 0)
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
                    var again = await FindCompaniesAsync(api, item, cancellationToken).ConfigureAwait(false);
                    if (again.Data.Count != 1 || again.HasMore)
                        throw;
                    (company, outcome) = await UpdateCompanyAsync(api, item, again.Data[0], cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                // 4. Present.
                (company, outcome) = await UpdateCompanyAsync(api, item, found.Data[0], cancellationToken).ConfigureAwait(false);
            }

            // 5. Aliases: add only, never remove.
            var known = new HashSet<string>(StringComparer.Ordinal) { NormalizeAlias(company.Name) };
            foreach (var alias in company.Aliases ?? new List<string>())
                known.Add(NormalizeAlias(alias));

            foreach (var alias in item.Aliases ?? Array.Empty<string>())
            {
                var key = alias == null ? string.Empty : NormalizeAlias(alias);
                if (key.Length == 0 || !known.Add(key))
                    continue;
                try
                {
                    var response = await api.AddCompanyAliasAsync(company.Id, new AddCompanyAliasRequest(alias!), cancellationToken: cancellationToken).ConfigureAwait(false);
                    company = response.Ok()
                        ?? throw new InvalidOperationException($"add_company_alias answered {(int)response.StatusCode} with no company.");
                }
                catch (TrackberryException error)
                {
                    // The company was created or changed already: the result still carries it.
                    return new CompanySyncResult(ErpSyncOutcome.Failed, item, company, error);
                }
                if (outcome == ErpSyncOutcome.Unchanged)
                    outcome = ErpSyncOutcome.Updated;
            }

            return new CompanySyncResult(outcome, item, company, null);
        }

        private static async Task<CompanyList> FindCompaniesAsync(ICompaniesApi api, ErpCompany item, CancellationToken cancellationToken)
        {
            var response = await api.ListCompaniesAsync(
                role: new Option<string>(RoleName(item.Role)),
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

        /// <summary>Sends a PATCH with only what differs (never <c>roles</c>: it replaces the whole list), or nothing.</summary>
        private static async Task<(Company Company, ErpSyncOutcome Outcome)> UpdateCompanyAsync(ICompaniesApi api, ErpCompany item, Company current, CancellationToken cancellationToken)
        {
            Option<string?> name = default, country = default, erpCode = default;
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
            // The lookup ignores case, so the code matched may differ from ours in case only; fix that on the default code.
            if (current.ErpCode != null
                && string.Equals(item.ErpCode, current.ErpCode, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(item.ErpCode, current.ErpCode, StringComparison.Ordinal))
            {
                erpCode = new Option<string?>(item.ErpCode);
                changed = true;
            }

            if (!changed)
                return (current, ErpSyncOutcome.Unchanged);

            var response = await api.UpdateCompanyAsync(current.Id, new UpdateCompanyRequest(name: name, country: country, erpCode: erpCode), cancellationToken: cancellationToken).ConfigureAwait(false);
            var updated = response.Ok()
                ?? throw new InvalidOperationException($"update_company answered {(int)response.StatusCode} with no company.");
            return (updated, ErpSyncOutcome.Updated);
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>Lower-cases and keeps only letters and digits, the way aliases are compared.</summary>
        internal static string NormalizeAlias(string value)
        {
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

        private static AmbiguousLookupException Ambiguous(string what, string key, IReadOnlyList<string> ids, bool moreExist)
        {
            var named = string.Join(", ", ids);
            var more = moreExist && ids.Count > 1 ? " (and more)" : moreExist ? " (and at least one more)" : string.Empty;
            return new AmbiguousLookupException($"More than one of the {what} has {key}: {named}{more}. Nothing was changed; resolve it in Trackberry or give a more specific key.", ids, moreExist);
        }
    }
}
