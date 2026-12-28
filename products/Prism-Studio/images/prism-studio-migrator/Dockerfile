# The image prism-studio-migrator (T12.4; L11, sections 6 and 7.1): `migrate --all` applies Prism Gateway's, Prism AI Workflow's and Prism-Agents'
# migrations, each by the component's own migrator, then Studio's, under the suite's advisory lock, and creates the hosts' login and Prism-Agents'
# management login when asked. It runs with the owner's connection before the hosts start, and exits. ./build.ps1 images stages
# artifacts/images/prism-studio-migrator and builds this file with that folder as the context:
#
#   docker buildx build -f images/prism-studio-migrator/Dockerfile -t prism-studio/prism-studio-migrator:dev artifacts/images/prism-studio-migrator
#   docker run --rm -e Prism__Studio__Stores__PostgreSql__OwnerConnectionString=... prism-studio/prism-studio-migrator:dev migrate --all
#
# The same base as prism-studio (the migrator references Studio's modules, which use ASP.NET Core's shared framework), so the two share their
# lower layers. Unprivileged, read-only, no secret in any layer.
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled@sha256:a6fc620aae47a926d932f1e076c5f0e97028e39ae3619ddffb8bdc7570b163d4

FROM ${RUNTIME_IMAGE}
ARG VERSION=
ARG SOURCE_REVISION=
WORKDIR /app
COPY app/ ./
COPY licenses/ /usr/share/licenses/prism-studio-migrator/
USER app
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_EnableDiagnostics=0
LABEL org.opencontainers.image.title="prism-studio-migrator" \
      org.opencontainers.image.description="Applies the schemas of Prism AI Studio and of the suite's components to PostgreSQL: migrate --all." \
      org.opencontainers.image.licenses="Apache-2.0" \
      org.opencontainers.image.source="products/Prism-Studio/images/prism-studio-migrator" \
      org.opencontainers.image.documentation="products/Prism-Studio/deploy/README.md" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${SOURCE_REVISION}"
ENTRYPOINT ["dotnet", "Prism.Studio.Migrator.dll"]
CMD ["migrate", "--all"]
