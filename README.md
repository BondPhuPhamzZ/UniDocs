# UniDocs — a course library students can actually study from

**Live:** [unidocs.bondpham.io.vn](https://unidocs.bondpham.io.vn) · **Release:** [v1.0.0](https://github.com/BondPhuPhamzZ/UniDocs/releases/tag/v1.0.0) · ASP.NET Core 8 · SQL Server · Gemini · Docker

![UniDocs home page](docs/screenshots/home.png)

## The problem

At university, study material is scattered. Slides sit in chat groups, past exams in personal Drive folders, and links stop working after a semester. A student who wants one answer reads a 60-slide deck to find it, and the people who share the most get nothing back.

UniDocs puts this material in one library per course. You can preview a document before you download it, and an AI reader answers questions from the document itself, citing the page it used. Sharing pays: each new upload earns download credits.

## What it does

| Feature | How it works | Result |
| --- | --- | --- |
| **Course library** | Documents are filed by course and type (lecture, exam, assignment) and searchable by title or course code. Cards show the real first page of each PDF. | Students find the right file without opening each one. |
| **Read with AI** | The server extracts text from PDF, DOCX and PPTX (with OCR for scanned PDFs), picks the most relevant passages, and sends only those to Gemini. Every answer lists its source passages and page numbers. | Answers can be checked against the original page instead of trusted blindly. |
| **Credits for sharing** | Each of a user's first 5 new uploads a day earns 2 credits, and every download costs one. Uploads are checked by content: corrupt, password-protected, macro-enabled and duplicate files are rejected. | The library grows from its own users, and the same file can't be uploaded twice. |
| **VIP plans** | VNPay checkout with signed IPN callbacks. VIP is granted only once per payment, and an admin can ask VNPay for the result when a callback is lost. | Payment logic was tested end to end in VNPay's Sandbox. Payments are paused on the live site. |
| **Administration** | Admins handle reports, users, courses and payments. | The library can be moderated without touching the database. |

## Screenshots

| Ask a document, with page citations | Upload |
| --- | --- |
| ![Read with AI](docs/screenshots/detail-ai.png) | ![Upload form](docs/screenshots/upload.png) |
| **VIP plans** (payments paused on the live site) | **Admin: course catalog** |
| ![Pricing](docs/screenshots/pricing.png) | ![Admin](docs/screenshots/admin.png) |

<img src="docs/screenshots/mobile.png" alt="Mobile layout" width="260" align="right">

On phones, the header collapses and a bottom navigation bar keeps Home, Courses, Upload and Account one tap away.

The sample documents in these screenshots were written for the demo.

<br clear="right">

## Technology and why it was chosen

| Technology | Used for | Outcome |
| --- | --- | --- |
| **ASP.NET Core 8 MVC + Razor Pages** | Public site (MVC) and admin area (Razor Pages) | One server-rendered app. Pages load fast without a JavaScript framework. |
| **Entity Framework Core 8 + SQL Server 2022** | Data model, code-first migrations, row locks for credits and payments | The schema upgrades itself on start-up. Two simultaneous requests can't spend the same credit or grant VIP twice. |
| **Google Gemini + keyword retrieval (BM25)** | Summaries and Q&A over a document | Only selected passages leave the server, and each answer is traceable to a page. |
| **PdfPig, Poppler, Tesseract (vie + eng)** | Text extraction, page previews, OCR of scanned pages | Vietnamese scanned handouts become searchable and readable by the AI. |
| **VNPay (Sandbox)** | Checkout, IPN, `querydr` reconciliation | HMAC-SHA512 signatures are checked on every callback. Processing is idempotent and locked per order. |
| **Tailwind CSS v3 (standalone CLI)** | Design system with `ud-*` components, no Bootstrap | One small stylesheet. CI rebuilds it and fails if the committed file differs. |
| **Cookie auth + BCrypt, rate limiting, anti-forgery** | Accounts and abuse protection | Login, upload and AI endpoints are throttled. Passwords are hashed. Every form is protected. |
| **Docker Compose + Cloudflare Tunnel** | SQL Server, app and proxy in one stack, published over HTTPS | Runs on a single machine with no open inbound ports. It restarts on its own after a reboot and has scripted backups. |
| **xUnit + GitHub Actions** | 80 tests, including tests of the full app against a real SQL Server | Every push is tested. CI also scans tracked files for credentials. |

```mermaid
flowchart LR
    U[Browser] -->|HTTPS| CF[Cloudflare]
    CF -->|Tunnel| T[cloudflared]
    T --> A[UniDocs app :8080]
    A --> DB[(SQL Server 2022)]
    A --> F[(Document storage)]
    A -->|selected passages| G[Gemini API]
    A <-->|checkout / IPN / querydr| V[VNPay]
```

## Run it yourself

### Option 1: Visual Studio or the .NET CLI (Windows, quickest)

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and SQL Server LocalDB, which comes with Visual Studio.

```powershell
git clone https://github.com/BondPhuPhamzZ/UniDocs.git
cd UniDocs
dotnet run --project UniDocs/UniDocs.csproj --launch-profile UniDocs
```

Open http://localhost:5000. On first start, the database is created and three sample courses are added. Register an account and upload a PDF.

Optional settings go in **User Secrets**, so they never live in the repository:

```powershell
# AI reader (without a key, Read with AI shows the matching passages only)
dotnet user-secrets set GeminiApiKey "<your key>" --project UniDocs/UniDocs.csproj
# First administrator, created on start-up if the e-mail is not registered yet
dotnet user-secrets set BootstrapAdmin:Email "admin@example.com" --project UniDocs/UniDocs.csproj
dotnet user-secrets set BootstrapAdmin:Password "<8-72 characters>" --project UniDocs/UniDocs.csproj
```

To read scanned PDFs on your machine, install [Poppler](https://github.com/oschwartz10612/poppler-windows/releases) and [Tesseract](https://github.com/tesseract-ocr/tesseract/releases) with the `vie` and `eng` languages. The Docker image already includes them.

### Option 2: Docker Compose (same stack as production)

You need Docker Desktop.

```powershell
# 1. Keep the settings file outside the repository and fill it in
Copy-Item deploy/unidocs.env.example ..\unidocs.env
#    UNIDOCS_VERSION=local, UNIDOCS_HOST=localhost, both SQL secrets, the connection string,
#    ADMIN_EMAIL / ADMIN_SECRET, and optionally GEMINI_API_KEY

# 2. Build the image and start the stack
docker build -f UniDocs/Dockerfile -t unidocs:local .
$env:COMPOSE_FILE = "deploy/compose.yml"; $env:COMPOSE_ENV_FILES = "..\unidocs.env"
docker compose up -d --wait db
docker compose exec -T db /opt/mssql-tools18/bin/sqlcmd -C -b -S localhost -U sa -i /unidocs/create-database.sql
docker compose up -d --wait
```

Open https://localhost. Caddy uses a local certificate, so your browser will warn you once. `/health/ready` checks the database and storage.

To publish without opening ports, add `deploy/compose.cloudflare.yml` to `COMPOSE_FILE` and set `CLOUDFLARE_TUNNEL_TOKEN`. To back up, run `deploy/backup.sh`. It writes a database backup, the document files and a `SHA256SUMS` file.

### Tests

```powershell
dotnet test UniDocs/Tests/UniDocs.Tests.csproj
```

The suite starts the real application against a temporary database, then deletes that database. On Windows it uses LocalDB. Elsewhere, set `UNIDOCS_TEST_SQL` to a SQL Server connection string. Gemini and VNPay are replaced with test doubles, so no keys are needed.

## Status and known limits

- **v1.0.0 is live** at [unidocs.bondpham.io.vn](https://unidocs.bondpham.io.vn), with the new interface, automatic restart after a reboot and off-machine backups.
- **VIP sales are paused** on purpose. Checkout, renewal, cancellation, insufficient-funds handling and duplicate-callback protection passed in VNPay's Sandbox. The manual **Check with VNPay** button sends a request that follows VNPay's specification, but the Sandbox answers with a generic `99` error. Unsigned answers are never trusted, so no order is changed.
- **Read with AI** reads text, including OCR text. It does not interpret charts, formulas drawn as images, or spreadsheets. Long summaries are built from a sample of passages, and the answer says so.

## Author

Phạm Gia Phú · university web programming project.
