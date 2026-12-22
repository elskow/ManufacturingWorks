using Aspire.Hosting;

var builder = DistributedApplication.CreateBuilder(args);

var postgresPassword = builder.AddParameter("postgres-password", "devpass", secret: true);

var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithImageTag("17")
    .WithDataVolume("manufacturingworks-aspire-pgdata");

var database = postgres.AddDatabase("Platform", "manufacturingworks");

var api = builder.AddDotnetProject("api", "../ManufacturingWorks.Api/ManufacturingWorks.Api.csproj")
    .WithReference(database)
    .WithExternalHttpEndpoints()
    .WaitFor(database);

var web = builder.AddDotnetProject("web", "../ManufacturingWorks.Web/ManufacturingWorks.Web.csproj")
    .WithEnvironment("Api__BaseUrl", api.GetEndpoint("http"))
    .WithExternalHttpEndpoints()
    .WaitFor(api);

builder.Build().Run();
