# The image prism-studio (T12.4; L11, section 7.1): the host with every role, the built web client under /app/web, and Prism Gateway, Prism AI
# Workflow and Prism-Agents as libraries in it. ./build.ps1 images builds it: it publishes the host (Release, deterministic, the client's build
# beside it) into artifacts/images/prism-studio/app, writes the licences and notices beside that, and builds this file with that folder as the
# context, so that the image holds exactly what was published and nothing of the repository. By hand, after ./build.ps1 images has staged it:
#
#   docker buildx build -f images/prism-studio/Dockerfile -t prism-studio/prism-studio:dev artifacts/images/prism-studio
#
# The base is ASP.NET Core's chiseled image, pinned by digest, as Prism-Agents' host image: no shell and no package manager, the unprivileged
# user app (uid 1654). Every file of the application belongs to root and is read-only to that user, so the container runs on a read-only file
# system with /tmp as its only writable place (the profiles mount a tmpfs there). The key ring, sessions and blobs are in PostgreSQL. No secret is
# in any layer: connection strings, the key ring's key and providers' keys come from the environment and mounted files at run time.
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled@sha256:a6fc620aae47a926d932f1e076c5f0e97028e39ae3619ddffb8bdc7570b163d4

FROM ${RUNTIME_IMAGE}
ARG VERSION=
ARG SOURCE_REVISION=
WORKDIR /app
COPY app/ ./
# The licence, the notice and the third-party notices (.NET packages and the web client's npm packages), where an image's licences are looked for.
COPY licenses/ /usr/share/licenses/prism-studio/
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_EnableDiagnostics=0 \
    OTEL_SERVICE_NAME=prism-studio \
    Prism__Studio__Host__Roles=all
EXPOSE 8080
# The host's own probe of /health/ready: the chiseled base has no shell and no curl.
HEALTHCHECK --interval=10s --timeout=5s --start-period=30s --retries=6 CMD ["dotnet", "/app/Prism.Studio.Host.dll", "probe"]
LABEL org.opencontainers.image.title="prism-studio" \
      org.opencontainers.image.description="Prism AI Studio: the host with every role, the web client, and Prism Gateway, Prism AI Workflow and Prism-Agents as libraries." \
      org.opencontainers.image.licenses="Apache-2.0" \
      org.opencontainers.image.source="products/Prism-Studio/images/prism-studio" \
      org.opencontainers.image.documentation="products/Prism-Studio/deploy/README.md" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${SOURCE_REVISION}"
ENTRYPOINT ["dotnet", "Prism.Studio.Host.dll"]
