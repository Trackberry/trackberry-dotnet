using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using Trackberry.Model;

namespace Trackberry
{
    /// <summary>What a sync helper did with one item.</summary>
    public enum ErpSyncOutcome
    {
        /// <summary>The ERP record was not in Trackberry and was created (a created company has its aliases added too).</summary>
        Created,

        /// <summary>The record was there and something differed: it was changed, or an alias was added.</summary>
        Updated,

        /// <summary>The record was there and already matched, or there was nothing to create (a discontinued article that Trackberry never had). No write was sent.</summary>
        Unchanged,

        /// <summary>Nothing more was done for this item; <c>Error</c> says why.</summary>
        Failed,
    }

    /// <summary>The role an ERP company plays: it narrows the lookup by ERP code and becomes the created company's only role.</summary>
    public enum ErpCompanyRole
    {
        /// <summary>A customer (the default).</summary>
        Customer = 0,

        /// <summary>A supplier.</summary>
        Supplier = 1,

        /// <summary>A forwarder.</summary>
        Forwarder = 2,
    }

    /// <summary>
    /// One article of the ERP as <c>SyncProductAsync</c> takes it. Numbers are strings, so leading
    /// zeros survive. Give <see cref="ErpArticleNumber"/> and <see cref="ErpSubArticleNumber"/> together (the
    /// article is then found by that pair and the attributes below are the ERP's word: a null attribute means
    /// "any value" and clears the stored one), or a <see cref="Sku"/> alone (a null attribute then means
    /// "leave as it is"). Send <see cref="Produce"/> as the English produce name in lower case and
    /// <see cref="OriginCountry"/> as the ISO alpha-2 code (<c>PE</c>, not <c>Peru</c>): Trackberry stores
    /// those forms, and any other spelling makes every run report <see cref="ErpSyncOutcome.Updated"/>. The same goes
    /// for <c>UK</c>, which is stored as <c>GB</c>, and for <see cref="PackFormat"/>, which the server compares by
    /// weight (<c>6000 g</c> and <c>6 kg</c> are the same pack): send the stored form. Every string is trimmed, and a
    /// whitespace-only one counts as null (runs of whitespace inside one collapse to a single space, as the server does for a SKU, description and unit). When the item has both ERP numbers and a SKU and the numbers find
    /// nothing, the article is looked up by SKU before one is created, and the update then gives it the numbers.
    /// </summary>
    public sealed class ErpProduct
    {
        /// <summary>The SKU. Needed to create the article, and to find it when there is no ERP number pair.</summary>
        public string? Sku { get; init; }

        /// <summary>The description; null leaves the stored one as it is.</summary>
        public string? Description { get; init; }

        /// <summary>The unit, for example <c>box</c>; null leaves the stored one as it is.</summary>
        public string? Unit { get; init; }

        /// <summary>The ERP article number, for example <c>11049</c>. Only valid together with <see cref="ErpSubArticleNumber"/>.</summary>
        public string? ErpArticleNumber { get; init; }

        /// <summary>The ERP sub-article number, for example <c>21</c>. Only valid together with <see cref="ErpArticleNumber"/>.</summary>
        public string? ErpSubArticleNumber { get; init; }

        /// <summary>The produce, as the English name in lower case (<c>avocado</c>).</summary>
        public string? Produce { get; init; }

        /// <summary>The variety (<c>Hass</c>).</summary>
        public string? Variety { get; init; }

        /// <summary>The calibre.</summary>
        public string? Calibre { get; init; }

        /// <summary>The pack format (<c>4 kg</c>).</summary>
        public string? PackFormat { get; init; }

        /// <summary>The origin as an ISO alpha-2 code (<c>PE</c>).</summary>
        public string? OriginCountry { get; init; }

        /// <summary>Organic or not; null when the ERP does not say (with ERP numbers, that clears the stored value).</summary>
        public bool? Organic { get; init; }

        /// <summary>True when the ERP no longer carries the article: an existing one is flagged discontinued, an absent one is not created. False reinstates a discontinued one.</summary>
        public bool Discontinued { get; init; }
    }

    /// <summary>
    /// One company of the ERP as <c>SyncCompanyAsync</c> takes it: a customer by default, or a supplier or forwarder.
    /// The company is found by its ERP code among the companies with that role (the lookup leaves out the
    /// organization's own companies and those with other roles). Strings are trimmed, and a whitespace-only one
    /// counts as null; runs of whitespace inside one collapse to a single space, as the server does with a name.
    /// Country <c>UK</c> is stored as <c>GB</c>: send <c>GB</c>, or every run reports
    /// <see cref="ErpSyncOutcome.Updated"/>. Aliases are compared the way Trackberry does, folding legal-form
    /// spellings (<c>S.L.</c> and <c>Sociedad Limitada</c>); one it already holds in another spelling reports
    /// <see cref="ErpSyncOutcome.Unchanged"/> but is still sent, as a request that changes nothing, on every run.
    /// <para>
    /// A company Trackberry already knows without this ERP code (it came from documents) is not found, so creating it
    /// fails with <c>company_exists</c>, since that is about its name or an alias. Set its ERP code once in
    /// Trackberry or with <c>update_company</c>, and the helper finds it from then on. A code held by a company
    /// of another role, or by an own company, is not found by the role lookup; a second lookup by code alone finds
    /// it, and the item fails with <see cref="ErpSyncConflictException"/>, creating and changing nothing.
    /// </para>
    /// </summary>
    public sealed class ErpCompany
    {
        /// <summary>The ERP code, for example <c>C-1001</c>. The company is found by it (case aside) among the companies of <see cref="Role"/>.</summary>
        public required string ErpCode { get; init; }

        /// <summary>The company's name. Needed to create it; on an existing one a different name renames it.</summary>
        public string? Name { get; init; }

        /// <summary>The country as an ISO alpha-2 code; null leaves the stored one as it is.</summary>
        public string? Country { get; init; }

        /// <summary>Other spellings of the name. Only ever added, never removed.</summary>
        public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();

        /// <summary>The company's role (default: customer).</summary>
        public ErpCompanyRole Role { get; init; } = ErpCompanyRole.Customer;
    }

    /// <summary>The result of syncing one <see cref="ErpProduct"/>.</summary>
    public sealed class ProductSyncResult
    {
        internal ProductSyncResult(ErpSyncOutcome outcome, ErpProduct item, Product? product, Exception? error)
        {
            Outcome = outcome;
            Item = item;
            Product = product;
            Error = error;
        }

        /// <summary>What was done.</summary>
        public ErpSyncOutcome Outcome { get; }

        /// <summary>The item this result is for, to map results back to your rows.</summary>
        public ErpProduct Item { get; }

        /// <summary>The product as Trackberry has it now; null when it was not found and not created (<see cref="ErpSyncOutcome.Failed"/>, or <see cref="ErpSyncOutcome.Unchanged"/> for a discontinued article that was never there).</summary>
        public Product? Product { get; }

        /// <summary>Why the item failed: a <see cref="TrackberryException"/> (read its <see cref="TrackberryException.Code"/>), an <see cref="ErpSyncValidationException"/> or an <see cref="AmbiguousLookupException"/>. Null unless <see cref="Outcome"/> is <see cref="ErpSyncOutcome.Failed"/>.</summary>
        public Exception? Error { get; }

        /// <summary>Throws <see cref="Error"/> when the item failed (keeping its stack trace); otherwise returns this result.</summary>
        public ProductSyncResult ThrowIfFailed()
        {
            if (Error != null)
                ExceptionDispatchInfo.Capture(Error).Throw();
            return this;
        }
    }

    /// <summary>The result of syncing one <see cref="ErpCompany"/>.</summary>
    public sealed class CompanySyncResult
    {
        internal CompanySyncResult(ErpSyncOutcome outcome, ErpCompany item, Company? company, Exception? error)
        {
            Outcome = outcome;
            Item = item;
            Company = company;
            Error = error;
        }

        /// <summary>What was done.</summary>
        public ErpSyncOutcome Outcome { get; }

        /// <summary>The item this result is for, to map results back to your rows.</summary>
        public ErpCompany Item { get; }

        /// <summary>The company as Trackberry has it now. A failed item still carries it when it got as far as finding, creating or changing the company (a PATCH or an alias add that failed after the lookup found it, or after it was created); null when it was never found.</summary>
        public Company? Company { get; }

        /// <summary>Why the item failed: a <see cref="TrackberryException"/>, an <see cref="ErpSyncValidationException"/>, an <see cref="ErpSyncConflictException"/> (the ERP code belongs to a company of another role) or an <see cref="AmbiguousLookupException"/>. Null unless <see cref="Outcome"/> is <see cref="ErpSyncOutcome.Failed"/>.</summary>
        public Exception? Error { get; }

        /// <summary>Throws <see cref="Error"/> when the item failed (keeping its stack trace); otherwise returns this result.</summary>
        public CompanySyncResult ThrowIfFailed()
        {
            if (Error != null)
                ExceptionDispatchInfo.Capture(Error).Throw();
            return this;
        }
    }

    /// <summary>The base of the errors the sync helpers raise themselves (the API's own errors stay <see cref="TrackberryException"/>).</summary>
    public abstract class ErpSyncException : Exception
    {
        /// <summary>Creates the exception.</summary>
        protected ErpSyncException(string message)
            : base(message)
        {
        }
    }

    /// <summary>The item cannot be synced as given (a missing SKU, one ERP number without the other, a blank ERP code, no name for a create). Nothing was sent for it.</summary>
    public sealed class ErpSyncValidationException : ErpSyncException
    {
        /// <summary>Creates the exception.</summary>
        public ErpSyncValidationException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// The ERP code the item carries already belongs to a company that is not a <see cref="ErpCompany.Role"/> of the
    /// item's role: another role, no role yet, or the organization's own company. The helper creates and changes
    /// nothing, because the code is unique in the organization and the record is not the item's to change.
    /// </summary>
    public sealed class ErpSyncConflictException : ErpSyncException
    {
        /// <summary>Creates the exception.</summary>
        public ErpSyncConflictException(string message, string companyId)
            : base(message)
        {
            CompanyId = companyId;
        }

        /// <summary>The id of the company that holds the code.</summary>
        public string CompanyId { get; }
    }

    /// <summary>
    /// The lookup found more than one record, so the helper does not guess which to change and writes
    /// nothing. For products this happens when a discontinued and an active product share an ERP number
    /// pair. The API keeps a company's ERP code unique in the organization, so for companies it is a
    /// safety net that should not fire.
    /// </summary>
    public sealed class AmbiguousLookupException : ErpSyncException
    {
        /// <summary>Creates the exception.</summary>
        public AmbiguousLookupException(string message, IReadOnlyList<string> ids, bool moreExist)
            : base(message)
        {
            Ids = ids;
            MoreExist = moreExist;
        }

        /// <summary>The ids of the records the lookup found (the first few when <see cref="MoreExist"/>).</summary>
        public IReadOnlyList<string> Ids { get; }

        /// <summary>True when the lookup said there are more matches than <see cref="Ids"/> lists.</summary>
        public bool MoreExist { get; }
    }
}
