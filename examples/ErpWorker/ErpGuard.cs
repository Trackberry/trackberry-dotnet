using Trackberry.Model;

namespace ErpWorkerExample;

/// <summary>An exception from the integrator's <see cref="IErp"/>, so that it is not mistaken for Trackberry's or the network's.</summary>
internal sealed class ErpFailure(Exception inner) : Exception(inner.Message, inner);

/// <summary>The worker's own state file could not be written: not Trackberry's or the ERP's failure, and it ends the pass.</summary>
internal sealed class StateFailure(Exception inner) : Exception(inner.Message, inner);

internal sealed class GuardedErp(IErp erp) : IErp
{
    private static T Run<T>(Func<T> call)
    {
        try { return call(); }
        catch (Exception e) { throw new ErpFailure(e); }  // Even its own timeouts (a TaskCanceledException from its HttpClient): never a requested stop.
    }

    public ErpRecord? Find(string shipmentId) => Run(() => erp.Find(shipmentId));
    public List<ErpError> Validate(Shipment shipment, ErpConsignment consignment) => Run(() => erp.Validate(shipment, consignment));
    public ErpRecord Create(Shipment shipment, ErpConsignment consignment) => Run(() => erp.Create(shipment, consignment));
    public ErpRecord Update(ErpRecord record, Shipment shipment, ErpConsignment consignment) => Run(() => erp.Update(record, shipment, consignment));
    public bool UpdateDates(ErpRecord record, Shipment shipment) => Run(() => erp.UpdateDates(record, shipment));
    public void MarkRecorded(ErpRecord record) => Run(() => { erp.MarkRecorded(record); return true; });
}
