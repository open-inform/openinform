namespace OpenInform.Unifi;

/// <summary>
/// The reference controller's HTTP API (the neighbor controller's
/// admin surface, as opposed to the read-only Mongo shadow). Used for the
/// one action the Mongo shadow cannot do: repointing a device at our
/// inform URL (devmgr "migrate"), which is what makes a move-in a
/// one-click operation instead of a manual per-device UI step.
/// </summary>
public interface IUnifiControllerApi
{
    /// <summary>
    /// Logs in and issues devmgr "migrate": the device gets the given
    /// inform URL in its next mgmt_cfg setparam and starts informing
    /// there. Throws on transport or API-level failure (rc != ok).
    /// </summary>
    Task RepointDeviceAsync(string site, string mac, string informUrl, CancellationToken ct);

    /// <summary>
    /// Cancels a pending UniFi-side migration after the device has returned.
    /// </summary>
    Task CancelDeviceMigrationAsync(string site, string mac, CancellationToken ct);
}
