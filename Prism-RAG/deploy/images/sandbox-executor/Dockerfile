# The remote sandbox executor of the Compose profile sandbox (WP-8.11): the ASP.NET runtime, the two interpreters the
# executor runs (Python and Node.js, from the distribution), and the executor published portable into app/. It runs as
# the image's non-root user; a program it runs has its folder under /work, which the Compose file mounts as a tmpfs.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 nodejs \
    && rm -rf /var/lib/apt/lists/*
COPY app/ /app/
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Sandbox__WorkRoot=/work
WORKDIR /app
USER 1654
EXPOSE 8080
ENTRYPOINT ["dotnet", "PrismRag.SandboxExecutor.dll"]
