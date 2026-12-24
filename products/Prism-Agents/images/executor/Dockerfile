# The image of the executor service of Prism-Agents (WP-6.6; design 10, section 9; SBX-17): the ASP.NET Core application that serves the remote
# sandbox protocol 1.1 and runs each request through the container provider, against the engine of the machine it runs on. The image is pushed
# nowhere by its build. build.ps1 executor-image builds it reproducibly and records its digests in image.lock.json (WP-9.6); by hand, from the root
# of Prism-Agents, with the suite's licence from the root of the repository:
#
#   docker buildx build -f images/executor/Dockerfile --build-context suite=../.. .
#
# Both bases are pinned by digest (an index, so every platform resolves to its own image); the application is published once, on the builder's
# own platform, as portable IL with no apphost, so the linux/amd64 and linux/arm64 images hold the same application bytes. The runtime base has
# no shell and no package manager, and runs as its non-root user. The executor's one privileged dependency is the container engine's socket,
# which the deployment mounts (README.md).

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled@sha256:a6fc620aae47a926d932f1e076c5f0e97028e39ae3619ddffb8bdc7570b163d4

# The suite's licence (the root of the repository): build.ps1 passes the root of the repository, two folders above Prism-Agents, as the named context `suite`.
FROM scratch AS suite

FROM --platform=$BUILDPLATFORM ${SDK_IMAGE} AS build
# The version and the commit the release builds from (build.ps1 passes them); empty, the project's version and no commit.
ARG VERSION=
ARG SOURCE_REVISION=
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 NUGET_XMLDOC_MODE=skip
WORKDIR /source
COPY global.json nuget.config .editorconfig Directory.Build.props Directory.Build.targets Directory.Packages.props BannedSymbols.txt ./
COPY build/local-feed/PrismAI.Gateway.Abstractions.*.nupkg build/local-feed/
COPY src/Prism.Agents.Abstractions src/Prism.Agents.Abstractions
COPY src/Prism.Agents.Sandbox.Container src/Prism.Agents.Sandbox.Container
COPY src/Prism.Agents.Sandbox.Executor src/Prism.Agents.Sandbox.Executor
# A continuous-integration build (paths mapped, deterministic); no git in the context, so the commit comes from SOURCE_REVISION.
RUN set -eu; \
    version=""; if [ -n "$VERSION" ]; then version="-p:Version=$VERSION"; fi; \
    dotnet publish src/Prism.Agents.Sandbox.Executor/Prism.Agents.Sandbox.Executor.csproj -c Release -o /app --nologo \
      -p:ContinuousIntegrationBuild=true -p:UseAppHost=false -p:EnableSourceControlManagerQueries=false \
      -p:SourceRevisionId="$SOURCE_REVISION" -p:RepositoryCommit="$SOURCE_REVISION" $version

FROM ${RUNTIME_IMAGE}
ARG VERSION=
ARG SOURCE_REVISION=
WORKDIR /app
COPY --from=build /app .
# The licence, the notice and the third-party notices of the application (NFR-LIC-1, NFR-LIC-3), where an image's licences are looked for.
COPY --from=suite LICENSE /usr/share/licenses/prism-agents/LICENSE
COPY NOTICE THIRD-PARTY-NOTICES.txt /usr/share/licenses/prism-agents/
# The base's unprivileged user; the deployment adds the group that owns the engine's socket.
USER app
ENV ASPNETCORE_URLS=https://+:8443 \
    DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8443
LABEL org.opencontainers.image.title="prism-agents-executor" \
      org.opencontainers.image.description="The executor service of Prism-Agents: the remote sandbox protocol 1.1 over the container provider." \
      org.opencontainers.image.licenses="Apache-2.0" \
      org.opencontainers.image.source="products/Prism-Agents/images/executor" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${SOURCE_REVISION}"
ENTRYPOINT ["dotnet", "Prism.Agents.Sandbox.Executor.dll"]
