# Fleet hub

The bundle in `deploy/hub` pins version `0.3.0` on mini at port 20491. Before first use, check that port is free and that this tag exists. The release workflow builds the image after CI passes. Set the GHCR package visibility to public on first publication, then verify an anonymous pull from a clean Docker credential directory.

## Configure and deploy

1. Use Fleet owner keys to set `FCFG_EDGE_ADDR` to the measured immediate edge peer recorded in the local address file, and set `MCBOX_TOKEN`. Grant both to `fleetcfg-hub` with `fleet-key allow <NAME> fleetcfg-hub`. Fleet may supply an empty value before a grant. Confirm the address is populated before granting the exported token. An empty address permits direct LAN sync requests. A malformed one prevents startup.
2. Ensure the app folder's `data` bind is writable by the image's app user (UID 1654). This directory holds `status.json`. Use the tailnet Fleet deploy path for the key-bearing bundle. Health requires a steady container for 15 seconds and `{"status":"ok"}` from the configured probe.
3. Set the config manifest's `hub` to `https://fleetcfg-hub.int.graf3x.com`. Check that a sync through the edge succeeds and a direct LAN request to port 20491 receives 403. Use a synthetic key for the canary and check a match without printing its value. The root status page shows the previous completed apply and the server receipt time.
4. Rotate the canary with `fleet-key set`. Confirm whether Fleet restart or redeploy injects the changed value (S1 rotation is pending). Confirm persisted status survives container recreation. After a manual T3 launcher restart, verify the resolved canary in memory. Desktop launcher behavior awaits S5.
5. Stop a test host's scheduled run for over 30 minutes and refresh the page. Re-enable the schedule and confirm the row recovers after the next successful sync.

Add each new exported name to Fleet `keys` and map it explicitly to `FCFG_SECRET_<NAME>` in Compose. The edge configuration has no export mapping.
