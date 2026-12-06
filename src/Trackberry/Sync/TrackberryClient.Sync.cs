using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Trackberry
{
    /// <summary>
    /// ERP sync helpers: make Trackberry's articles and companies match your ERP's, one call per record.
    /// <code>
    /// var result = await trackberry.SyncProductAsync(new ErpProduct
    /// {
    ///     Sku = "AVO-HASS-4KG", ErpArticleNumber = "11049", ErpSubArticleNumber = "21", Produce = "avocado", OriginCountry = "PE",
    /// });
    /// </code>
    /// A single call looks the record up, then creates it, changes only what differs, or sends nothing.
    /// It is safe to run again: a second run over the same data is all <see cref="ErpSyncOutcome.Unchanged"/>.
    /// The API's 4xx errors about one item (400, 404, 409, 422 and the like) and the helpers' own
    /// (<see cref="ErpSyncValidationException"/>, <see cref="ErpSyncConflictException"/>,
    /// <see cref="AmbiguousLookupException"/>) come back as <see cref="ErpSyncOutcome.Failed"/> results with
    /// <c>Error</c> set, so a batch carries on past a bad row; call <c>ThrowIfFailed()</c> on a result to have
    /// it thrown instead. Errors that would hit every item are never turned into results: a bad token
    /// (<see cref="AuthenticationException"/>), a missing scope (<see cref="PermissionException"/>), the rate limit
    /// once the retries are spent (<see cref="RateLimitException"/>), a 5xx, network failures and timeouts after
    /// the retries, cancellation, a <c>JsonException</c> and bugs. They abort a batch, and running it again is
    /// safe because the helpers only write what differs.
    /// </summary>
    public sealed partial class TrackberryClient
    {
        /// <summary>
        /// Creates the article, changes what differs, or does nothing, so it matches the ERP's record. It is found by
        /// its ERP article and sub-article number when the item has both, else by its SKU, among active and
        /// discontinued products alike. Two matches is an <see cref="AmbiguousLookupException"/> (Failed) and
        /// nothing is written.
        /// </summary>
        /// <param name="item">The ERP article. Send <c>Produce</c> as the lower-case English name and <c>OriginCountry</c> as the ISO alpha-2 code.</param>
        /// <param name="cancellationToken">Cancels the call.</param>
        public Task<ProductSyncResult> SyncProductAsync(ErpProduct item, CancellationToken cancellationToken = default) =>
            ErpSync.SyncProductAsync(ProductsAndOrders, item, cancellationToken);

        /// <summary>
        /// <see cref="SyncProductAsync"/> for each item in turn: one result per item, in the order given. A failed
        /// item does not stop the others, but an error that would hit every item (a bad token, a missing scope, the
        /// rate limit, a 5xx, a network failure, cancellation) is thrown and aborts the batch; running it again is safe.
        /// </summary>
        public Task<IReadOnlyList<ProductSyncResult>> SyncProductsAsync(IEnumerable<ErpProduct> items, CancellationToken cancellationToken = default) =>
            ErpSync.SyncProductsAsync(ProductsAndOrders, items, cancellationToken);

        /// <summary>
        /// Creates the company, changes what differs, or does nothing, so it matches the ERP's record, and adds the
        /// aliases it lacks (never removing one). It is found by its ERP code among the companies with the item's
        /// role (a customer unless the item says otherwise). Roles are only set on a new company.
        /// </summary>
        /// <param name="item">The ERP customer (or supplier, or forwarder).</param>
        /// <param name="cancellationToken">Cancels the call.</param>
        public Task<CompanySyncResult> SyncCompanyAsync(ErpCompany item, CancellationToken cancellationToken = default) =>
            ErpSync.SyncCompanyAsync(Companies, item, cancellationToken);

        /// <summary>
        /// <see cref="SyncCompanyAsync"/> for each item in turn: one result per item, in the order given. A failed
        /// item does not stop the others, but an error that would hit every item (a bad token, a missing scope, the
        /// rate limit, a 5xx, a network failure, cancellation) is thrown and aborts the batch; running it again is safe.
        /// </summary>
        public Task<IReadOnlyList<CompanySyncResult>> SyncCompaniesAsync(IEnumerable<ErpCompany> items, CancellationToken cancellationToken = default) =>
            ErpSync.SyncCompaniesAsync(Companies, items, cancellationToken);
    }
}
