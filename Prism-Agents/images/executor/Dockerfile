# The image of the executor service of Prism-Agents (WP-6.6; design 10, section 9; SBX-17): the ASP.NET Core application that serves the remote
# sandbox protocol 1.1 and runs each request through the container provider, against the engine of the machine it runs on. Built from the root
# of Prism-Agents: docker build -f images/executor/Dockerfile . The image is pushed nowhere by its build.
#
# The runtime base has no shell and no package manager, and runs as its non-root user. The executor's one privileged dependency is the container
# engine's socket, which the deployment mounts (README.md). A release pins both bases by digest, as images/sandbox does; until then they are
# named by tag here.

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:11.0-noble-chiseled

FROM ${SDK_IMAGE} AS build
WORKDIR /source
COPY global.json nuget.config Directory.Build.props Directory.Build.targets Directory.Packages.props BannedSymbols.txt NOTICE THIRD-PARTY-NOTICES.txt ./
COPY build/local-feed build/local-feed
COPY src/Prism.Agents.Abstractions src/Prism.Agents.Abstractions
COPY src/Prism.Agents.Sandbox.Container src/Prism.Agents.Sandbox.Container
COPY src/Prism.Agents.Sandbox.Executor src/Prism.Agents.Sandbox.Executor
RUN dotnet publish src/Prism.Agents.Sandbox.Executor/Prism.Agents.Sandbox.Executor.csproj -c Release -o /app --nologo -p:ContinuousIntegrationBuild=true

FROM ${RUNTIME_IMAGE}
WORKDIR /app
COPY --from=build /app .
# The base's unprivileged user; the deployment adds the group that owns the engine's socket.
USER app
ENV ASPNETCORE_URLS=https://+:8443 \
    DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8443
ENTRYPOINT ["dotnet", "Prism.Agents.Sandbox.Executor.dll"]
