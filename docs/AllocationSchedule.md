# Allocation cutoff configuration

Admin edits three time inputs in System Configuration → Order Allocation. The versioned business configuration key is `allocation.cutoff_times`, an array of exactly three strictly increasing `HH:mm` local times. Times use Vietnam UTC+7 and minute precision. The server projects defaults `["09:00","13:00","17:00"]` when the key has not been published; no configuration seed is required.

The existing configuration PUT and batch PUT endpoints validate and publish the setting, retaining prior versions. Only Admin can write. `GET /api/v1/allocation/purchase-order-batches/schedule` exposes the effective array to users allowed to read allocation batches; it does not grant configuration write access.

The worker reads the current setting on each 30-second sweep and passes the resolved cutoff to the planner. A schedule edit therefore affects unplanned queued requests without restarting the API. An in-flight sweep retains the schedule it already read. Orders submitted exactly at a cutoff belong to that cutoff; requests after the last slot belong to the first slot on the next Vietnam date.

Planned batches retain `AllocationRun.BatchCutoffAt`. Approval validates the saved batch rather than requiring the timestamp to occur in the newly published schedule, so an Admin edit does not invalidate historical or waiting batch review.

The portal configuration form and Allocation page read the effective server values. Warehouse dispatch slots in `eta.schedule` are separate and are not modified by this setting.
