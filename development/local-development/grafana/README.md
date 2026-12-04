# Grafana dashboard provisioning

This directory is ready for source-controlled Grafana dashboards. Add dashboard JSON files to `dashboards/`; Grafana checks the directory every 10 seconds and places them in the **EMSmart** folder.

The `grafana/otel-lgtm:0.19.1` image starts Grafana from `/otel-lgtm`, so its active provisioning directory is `/otel-lgtm/grafana/conf/provisioning`. `AppHost/AppHost.cs` mounts the provider and dashboard directory:

```csharp
.WithVolume("local-development_otel", "/data")
.WithBindMount(
    "../grafana/provisioning/dashboards/emsmart.yaml",
    "/otel-lgtm/grafana/conf/provisioning/dashboards/emsmart.yaml",
    isReadOnly: true)
.WithBindMount(
    "../grafana/dashboards",
    "/otel-lgtm/emsmart-dashboards",
    isReadOnly: true)
```

Relative bind-mount sources are resolved from the AppHost project directory. Mounting one provider file into the image's active provisioning directory keeps the LGTM image's built-in datasource and dashboard providers. Do not point `GF_PATHS_PROVISIONING` at this directory: replacing the provisioning root would hide those built-in providers.

## Apply to the persistent container

Docker cannot add mounts to the existing `local-development-otel-1` container. After stopping the Aspire AppHost, recreate only that container without deleting its named data volume:

```sh
docker rm -f local-development-otel-1
# Start the Aspire AppHost again.
```

Do not pass `--volumes` and do not remove `local-development_otel`. The recreated container reuses that volume at `/data`, preserving the existing LGTM data.

## Verify at runtime

After Aspire recreates the container, verify both mounts and ask Grafana to reload dashboard provisioning:

```sh
docker inspect local-development-otel-1 \
  --format '{{range .Mounts}}{{println .Source "->" .Destination}}{{end}}'
docker exec local-development-otel-1 sh -lc \
  'cat /otel-lgtm/grafana/conf/provisioning/dashboards/emsmart.yaml && test -d /otel-lgtm/emsmart-dashboards'
curl -fsS -u admin:admin -X POST \
  http://localhost:3000/api/admin/provisioning/dashboards/reload
```

The dashboard directory is intentionally empty for now, so a successful reload does not create an EMSmart dashboard yet.

Use Grafana's dashboard JSON model, not an HTTP API wrapper containing a `dashboard` field. Give each dashboard a stable `uid`. File changes update that dashboard; deleting its file removes the provisioned dashboard. Edit the JSON in this folder because these dashboards are read-only in Grafana. The image's existing Prometheus, Loki, and Tempo data sources remain available.
