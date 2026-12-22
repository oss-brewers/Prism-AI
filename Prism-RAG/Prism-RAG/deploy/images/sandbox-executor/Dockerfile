# The remote sandbox executor of the Compose profile sandbox (WP-8.11): the ASP.NET runtime, the two interpreters the
# executor runs (Python from the distribution, Node.js as the official build), and the executor published portable into
# app/. It runs as the image's non-root user; a program it runs has its folder under /work, which the Compose file mounts
# as a tmpfs. Both images are pinned by the digest of their multi-platform index, so each platform takes its own (WP-9.7).
#
# The distribution's Node.js is 18, out of support, and its fetch client depends on @fastify/busboy 2.0.0, which has a
# high vulnerability; the official build of the long-term-support line carries its own client. Only the node binary is
# copied, not npm, and it needs libatomic (D-R1-39).
FROM node:26-bookworm-slim@sha256:4a5807762790d6e489c993634938788d597859e636be4c5219f4f3690119ba2f AS node
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4
RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 libatomic1 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY app/ /app/
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Sandbox__WorkRoot=/work
WORKDIR /app
USER 1654
EXPOSE 8080
ENTRYPOINT ["dotnet", "PrismRag.SandboxExecutor.dll"]
