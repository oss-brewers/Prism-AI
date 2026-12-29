# Prism AI Workflow's migrator, built by deploy.ps1 images from Prism AI Workflow's source at this commit:
#   docker build -f deploy/workflow/migrator/Dockerfile --build-context migrator=deploy/workflow/migrator \
#     --build-context gateway-feed=products/Prism-Gateway/build/local-feed -t prism-workflow-migrator:<version> products/Prism-Workflow
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build

# Prism AI Workflow's nuget.config reads Prism Gateway's packages from ../Prism-Gateway/build/local-feed.
COPY --from=gateway-feed . /Prism-Gateway/build/local-feed/
COPY . /src/
COPY --from=migrator Prism.Suite.WorkflowMigrator.csproj Program.cs /migrator/
RUN dotnet restore /migrator/Prism.Suite.WorkflowMigrator.csproj --configfile /src/nuget.config
RUN dotnet publish /migrator/Prism.Suite.WorkflowMigrator.csproj --configuration Release --no-restore --output /app /p:UseAppHost=false

# The stores project brings in the ASP.NET Core framework.
FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
ENV DOTNET_EnableDiagnostics=0
COPY --from=build /app .
USER app
ENTRYPOINT ["dotnet", "Prism.Suite.WorkflowMigrator.dll"]
