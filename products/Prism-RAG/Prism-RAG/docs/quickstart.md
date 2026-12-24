# Quick start

**Level:** Beginner · **Status:** Available from release R1 (WP-4.12) · **Time:** about 15 minutes

## In short

This page takes you from nothing to the first cited answer: Prism-RAG and PostgreSQL in two containers on your machine, an administrator, a model provider, a dataset with a document, and an assistant that answers from it with a citation you can open. It is journey J1 of the product specification, and the browser and end-to-end tests walk the same steps.

It uses the **Minimal** profile of `deploy/compose/minimal`: one application container with every role, PostgreSQL for everything else, and the files you upload on a Docker volume. For a deployment others reach over a network, read [Deployment profiles](operate/deployment-profiles.md) and [Security hardening](operate/security-hardening.md) first.

## What you need

| Tool | Why |
|---|---|
| Docker Desktop or Docker Engine with Compose v2, running | The two containers |
| The source of Prism-RAG and the .NET 10 SDK | To build the images, until they are published to a registry, and for the `prismrag` command-line tool |
| A model provider | An OpenAI API key, an Ollama server, or any OpenAI-compatible endpoint (vLLM, LM Studio, a gateway), with a chat model and an embedding model |

## 1. Build the images

From the `Prism-RAG` folder of the source:

```powershell
./build.ps1 images
```

This builds `prismrag/api` (the host with the web client) and `prismrag/migrator` into your local Docker, tagged with the version of the source, `0.1.0` for R1. The first build installs the web client's packages and takes a few minutes.

## 2. Create the secrets and the settings

```powershell
dotnet run --project src/Hosts/PrismRag.Cli -- admin compose init deploy/compose
```

This creates three files under `deploy/compose/secrets/` with random values — the database password, the key that encrypts the secrets you store (such as API keys of model providers), and the one-time code that creates the first administrator — and `deploy/compose/minimal/.env` from `.env.example`. It never replaces a file that exists. Keep `key_encryption_key` safe and backed up: without it, the stored secrets cannot be read.

Without the tool, create the three files by hand with random values, and copy `.env.example` to `.env`.

`.env` allows sign-in over plain HTTP, which is right for `http://localhost:8080` on your own machine and wrong anywhere else. If port 8080 is taken, change `PRISMRAG_HTTP_PORT` and `PRISMRAG_PUBLIC_URL` in it.

## 3. Start it

```powershell
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
```

PostgreSQL starts, the migrator applies the schema and stops, and then the application starts. `--wait` returns once it is healthy, usually within a minute; `docker compose -f deploy/compose/minimal/compose.yaml ps` shows each service.

## 4. Create the administrator

Open <http://localhost:8080/bootstrap>, enter the code from `deploy/compose/secrets/bootstrap_token`, your e-mail address, a name and a password of at least 12 characters. The code works once. Then sign in.

## 5. Connect a model provider

Under **Model providers**, add an instance:

- **OpenAI**: your API key.
- **Ollama**: the server's address, such as `http://host.docker.internal:11434` for one on your machine. A provider on a private address must also be allowed by name: add `PrismRag__Models__Http__AllowedHosts__0: host.docker.internal` to the `prismrag` service's `environment` and start it again.
- **OpenAI-compatible**: the endpoint's base URL and key. An endpoint that does not list its embedding model's vector width needs the model added by hand, with the width.

Then choose the workspace's **default models**: one chat model and one embedding model. The model playground checks both with a test prompt.

## 6. Add knowledge

Under **Datasets**, create a dataset and upload a document: a PDF, Word, Excel, Markdown, HTML, CSV or text file. It is parsed, chunked and indexed in the background; its row says *Succeeded* when it is ready. **Retrieval test** shows what a question finds in it, with every score.

## 7. Ask a question

Under **Chat**, create an assistant, choose the dataset in its settings and save. Ask a question the document answers. The answer streams in with numbered citations: hover one to read the passage, choose it to open the source.

## Stop, start and remove

| To | Run |
|---|---|
| Stop, keeping everything | `docker compose -f deploy/compose/minimal/compose.yaml down` |
| Start again | `docker compose -f deploy/compose/minimal/compose.yaml up -d --wait` |
| Remove everything, data included | `docker compose -f deploy/compose/minimal/compose.yaml down -v` |

Sessions end when the application restarts; sign in again.

## When a step fails

| What you see | What to do |
|---|---|
| `port is already allocated` | Another program uses the port: change `PRISMRAG_HTTP_PORT` and `PRISMRAG_PUBLIC_URL` in `.env` |
| `set PRISMRAG_VERSION` | `.env` is missing: step 2 creates it |
| The application is not healthy | `docker compose -f deploy/compose/minimal/compose.yaml logs prismrag` says why; a missing secret file names its setting |
| *Use HTTPS* when signing in | `PRISMRAG_ALLOW_PLAIN_HTTP` is not `true` in `.env`, or `.env` was not read |
| A document fails to ingest | Its row says why; most often the embedding model cannot be reached: check the provider under **Model providers** |
