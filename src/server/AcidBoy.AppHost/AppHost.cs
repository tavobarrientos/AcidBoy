// Runs the AcidBoy server for development: dotnet run --project src/server/AcidBoy.AppHost
// Needs Docker (or Podman) for PostgreSQL. The Aspire dashboard shows the resources, logs, traces and metrics.

var builder = DistributedApplication.CreateBuilder(args);

// The password is generated on the first run and kept in the AppHost's user secrets
// (Parameters:postgres-password), so the persistent container and its volume keep working across runs.
var dbUser = builder.AddParameter("postgres-user", "acidboy");

var postgres = builder.AddPostgres("postgres", dbUser)
    .WithImageTag("17")
    .WithDataVolume("acidboy-aspire-db")
    .WithLifetime(ContainerLifetime.Persistent);

var database = postgres.AddDatabase("acidboy");

builder.AddProject<Projects.AcidBoy_Server>("server")
    .WithReference(database, connectionName: "AcidBoy") // ConnectionStrings:AcidBoy, as without Aspire
    .WaitFor(database)
    .WithHttpHealthCheck("/health")
    .WithUrlForEndpoint("http", url => url.DisplayText = "Server")
    .WithUrlForEndpoint("http", _ => new ResourceUrlAnnotation { Url = "/admin", DisplayText = "Admin dashboard" });

builder.Build().Run();
