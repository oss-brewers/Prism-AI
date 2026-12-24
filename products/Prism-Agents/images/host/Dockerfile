# The image of the reference host of Prism-Agents (WP-8.12; design 11, section 11.1): hosts/Prism.Agents.Host, the prism-agents tool and the
# operator console (src/Prism.Agents.WebUI.Operator), which deploy/ runs. The image is pushed nowhere by its build. build.ps1 host-image builds
# it reproducibly and records its digests in image.lock.json; deploy/publish-image.ps1 builds and, only with -Push, pushes it; by hand, from the
# root of Prism-Agents, with the suite's licence from the root of the repository and the local feed filled (build.ps1 gateway-feed, workflow-feed):
#
#   docker buildx build -f images/host/Dockerfile --build-context suite=../.. -t prism-agents/host:dev .
#
# One image, three uses:
#   the host (the entrypoint)    docker run ... prism-agents/host
#   the tool                     docker run ... --entrypoint dotnet prism-agents/host exec --runtimeconfig /app/Prism.Agents.Host.runtimeconfig.json
#                                    /app/cli/Prism.Agents.Cli.dll migrate        (deploy/compose.yaml and deploy.ps1 cli spell it out)
#   the console under /console   Prism__Agents__Host__Console=true (the default)
#
# Every base is pinned by digest (an index, so every platform resolves to its own image). The console and the .NET applications are built once,
# on the builder's own platform (the console is static files; the applications portable IL with no apphost), so the linux/amd64 and
# linux/arm64 images hold the same application bytes. The runtime base is ASP.NET Core's chiseled image: no shell and no package manager, a
# non-root user. The tool runs with the host's runtime configuration, so that the host's composition, which it loads with --host, finds ASP.NET
# Core beside it. No secret is part of any layer: connection strings, provider keys and the token's signing key or identity provider come from
# the environment or mounted configuration at run time.

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled@sha256:a6fc620aae47a926d932f1e076c5f0e97028e39ae3619ddffb8bdc7570b163d4
ARG NODE_IMAGE=node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb

# The suite's licence (the root of the repository): build.ps1 and publish-image.ps1 pass the root of the repository, two folders above Prism-Agents, as the named context `suite`.
FROM scratch AS suite

# ---------------------------------------------------------------- the operator console, built with /console/ as its base
FROM --platform=$BUILDPLATFORM ${NODE_IMAGE} AS console
ENV NPM_CONFIG_UPDATE_NOTIFIER=false NPM_CONFIG_FUND=false NPM_CONFIG_AUDIT=false PRISM_WEBUI_BASE=/console/
WORKDIR /console
COPY src/Prism.Agents.WebUI.Operator/package.json src/Prism.Agents.WebUI.Operator/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/Prism.Agents.WebUI.Operator/ ./
RUN npm run build

# ---------------------------------------------------------------- the host and the tool
FROM --platform=$BUILDPLATFORM ${SDK_IMAGE} AS build
# The version and the commit the image is built from (build.ps1 and publish-image.ps1 pass them); empty, the project's version and no commit.
ARG VERSION=
ARG SOURCE_REVISION=
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 NUGET_XMLDOC_MODE=skip
WORKDIR /source
COPY global.json nuget.config .editorconfig Directory.Build.props Directory.Build.targets Directory.Packages.props BannedSymbols.txt ./
COPY build/local-feed/PrismAI.Gateway*.nupkg build/local-feed/PrismAI.Workflow*.nupkg build/local-feed/
COPY src/ src/
COPY hosts/Prism.Agents.Host/ hosts/Prism.Agents.Host/
# A continuous-integration build (paths mapped, deterministic); no git in the context, so the commit comes from SOURCE_REVISION.
RUN set -eu; \
    version=""; if [ -n "$VERSION" ]; then version="-p:Version=$VERSION"; fi; \
    flags="-c Release --nologo -p:ContinuousIntegrationBuild=true -p:UseAppHost=false -p:EnableSourceControlManagerQueries=false -p:SourceRevisionId=$SOURCE_REVISION -p:RepositoryCommit=$SOURCE_REVISION $version"; \
    dotnet publish hosts/Prism.Agents.Host/Prism.Agents.Host.csproj -o /app $flags; \
    dotnet publish src/Prism.Agents.Cli/Prism.Agents.Cli.csproj -o /app/cli $flags

# ---------------------------------------------------------------- the image
FROM ${RUNTIME_IMAGE}
ARG VERSION=
ARG SOURCE_REVISION=
WORKDIR /app
COPY --from=build /app .
COPY --from=console /console/dist ./wwwroot/console
# The licence, the notice and the third-party notices (NFR-LIC-1, NFR-LIC-3), where an image's licences are looked for; the console's own
# notices are beside it, in wwwroot/console/THIRD-PARTY-NOTICES.txt.
COPY --from=suite LICENSE /usr/share/licenses/prism-agents/LICENSE
COPY NOTICE THIRD-PARTY-NOTICES.txt /usr/share/licenses/prism-agents/
# The base's unprivileged user. Nothing is exported unless OTEL_EXPORTER_OTLP_ENDPOINT is set.
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    OTEL_SERVICE_NAME=prism-agents \
    PRISM_AGENTS_HOST=/app/Prism.Agents.Host.dll
EXPOSE 8080
# The host's own probe: the chiseled base has no shell and no curl.
HEALTHCHECK --interval=10s --timeout=5s --start-period=30s --retries=6 CMD ["dotnet", "/app/Prism.Agents.Host.dll", "probe"]
LABEL org.opencontainers.image.title="prism-agents-host" \
      org.opencontainers.image.description="The reference host of Prism-Agents: the server package's routes and the operator console over the runtime, Prism Gateway in process, PostgreSQL stores and the Prism AI Workflow run host, with the prism-agents tool." \
      org.opencontainers.image.licenses="Apache-2.0" \
      org.opencontainers.image.source="products/Prism-Agents/images/host" \
      org.opencontainers.image.documentation="products/Prism-Agents/deploy/README.md" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${SOURCE_REVISION}"
ENTRYPOINT ["dotnet", "Prism.Agents.Host.dll"]
