# AGENTS.md

Guidance for coding agents working in this repository. The README is the full reference; this file is the short
version of what to run, what not to touch and how changes flow through the stack.

## Layout

| Path | What |
| --- | --- |
| `apphost.cs` | Aspire AppHost (file-based): sql, meilisearch, seq, keycloak, ollama (native `ollama serve`, chat model), cms, commerce, api, web |
| `src/Cms` | Headless Umbraco 18. Schema in `uSync/v18`; seeding, webhooks and Delivery API query extensions in `Headless/` |
| `src/Commerce` | nopCommerce 4.90 image. Schema, settings, seeder, fake card and JSON endpoints in the `Nop.Plugin.Misc.Headless` plugin; admin staff sign-in (OIDC) in `Nop.Plugin.ExternalAuth.Staff` |
| `src/Api` | .NET 10 minimal API. `Contracts/` is the public contract; `Content/`, `Search/` and `Commerce/` hold the ports (`IContentSource`, `ISearchIndex`, `ICommerceSource`, `IProductIndex`) and their adapters; `Chat/` is the site assistant (Ollama `IChatClient`, grounded through the search ports) |
| `src/Web` | Astro 7 SSR + Tailwind 4 + Starwind UI (no UI framework). Talks only to the API (server-side) |
| `infra/terraform` | Azure deployment |
| `.template.config` | `dotnet new` template: project name forms, `--demo`, random host ports |
| `tests/Api.Tests` | xUnit tests for the API (fixtures captured from Umbraco in `Fixtures/delivery`, in the commerce plugin's shape in `Fixtures/nopcommerce`) |

## Commands

```sh
dotnet build AspireTest.slnx && dotnet test AspireTest.slnx   # API/CMS build and tests
dotnet build apphost.cs                                        # AppHost
(cd src/Web && npm run check)                                  # astro check (types)
terraform -chdir=infra/terraform fmt -check -recursive

aspire start && aspire describe        # run detached; aspire stop to stop
aspire logs <resource>                 # cms, api, web, ...
```

On a running AppHost, rebuild one .NET resource instead of restarting everything (Aspire MCP
`execute_resource_command` with `rebuild` on `cms` or `api`). Environment changes in `apphost.cs` need an AppHost
restart. The web runs `npm run dev` and hot-reloads.

## Generated files: never edit by hand

| File | Regenerate with | CI fails when stale |
| --- | --- | --- |
| `src/Api/Content/Umbraco/delivery-api.json` | `node scripts/gen-delivery-api.mjs --from http://localhost:<cms http port>` (running CMS) | — |
| `src/Api/Content/Umbraco/DeliveryApiModels.g.cs` | `node scripts/gen-delivery-api.mjs` | yes |
| `src/Api/openapi/Api.json` | `dotnet build src/Api` | yes |
| `src/Web/src/lib/api/schema.d.ts` | `cd src/Web && npm run gen:api` (after the API build) | yes |
| README architecture diagram | `node scripts/gen-architecture.mjs` | warning; CI commits it on main |

## Adding a content type or block (end to end)

1. **CMS schema**: add/edit `src/Cms/uSync/v18/ContentTypes/*.config` (or edit in the backoffice, which exports
   there). Register blocks in `DataTypes/ContentBlocks.config`, allowed children in the parent type's `<Structure>`.
   An existing database only imports uSync on first boot: import in the backoffice (Settings > uSync > Import),
   then restart the cms.
2. **Delivery API models**: refresh `delivery-api.json` from the running CMS and regenerate the models (table above).
3. **API**: map the new type in `DeliveryApiMapper` (unknown types and blocks are skipped or passed through, never
   fatal), add contract records in `Contracts/` (blocks need a `[JsonDerivedType]` on `Block`), index it in
   `SearchDocument.FromPage`, and exclude item types from navigation in `UmbracoContentSource.GetNavigationAsync`.
   Add mapper tests.
4. **Web**: `npm run gen:api`, export the type in `src/lib/api/client.ts`, render it (`BlockList.astro`,
   `[...slug].astro`). Prefer extending existing components over copies.
5. **Demo content** (optional): `ContentSeeder.cs`; it must stay idempotent and top up existing installs.
6. **Docs**: README content model table and API section.

## Changing the commerce backend (nopCommerce)

- Everything headless lives in the plugin `src/Commerce/Nop.Plugin.Misc.Headless`: the JSON endpoints, the fake card,
  the customer mapping and the admin shortcut `/admin/headless/product-by-sku/{sku}`. Schema and settings (product
  attributes, currency, payment) are created by the plugin's install and update steps, which only add what is missing;
  add a field there so existing databases get it on the next start.
- Demo products are seeded through `POST /headless/seed` (only with `DEMO_CONTENT=true`); it must stay idempotent.
- Endpoint shapes are mirrored by `src/Api/Commerce/NopCommerce/NopCommerceModels.cs`; there is no generated client, so
  update both sides and the fixtures in `tests/Api.Tests/Fixtures/nopcommerce`. Responses are camelCase
  (System.Text.Json web defaults, not nopCommerce's MVC settings).
- Staff sign-in to the admin is the plugin `src/Commerce/Nop.Plugin.ExternalAuth.Staff` (OIDC_* env, Keycloak client
  `commerce`). Identities map to customers only through external authentication records (`sub`), never by email;
  keep it that way. A new plugin needs a `COPY` and `dotnet build` in the Dockerfile; the entrypoint queues plugins
  that an existing install does not know yet. Plugin packages must not need newer versions of libraries Nop.Web
  already ships (they are deleted from the plugin output, e.g. Microsoft.IdentityModel 7.7.1).
- Rebuild the image by restarting the AppHost (`commerce` is a Dockerfile resource).

## Rules

- **Template**: the repo is also a `dotnet new` template. Keep the name forms `AspireTest` / `aspire-test` /
  `aspiretest` and host ports written as `localhost:<port>` or `port: <port>` so substitution still finds them; new
  fixed host ports need a symbol in `.template.config/template.json`.
- **Secrets**: all secrets are Aspire parameters in the AppHost user secrets (`scripts/init-secrets.sh`). Never put
  them in `appsettings*.json`, `.env` or code, and never read or print their values; ask the user to run
  `aspire secret get ...` themselves when one is needed.
- **Demo content is opt-in** (`DemoContent:Enabled` for the CMS and `DEMO_CONTENT` for nopCommerce, from `DemoContent` in
  `apphost.cs` and `local.demo_content` in `containerapps.tf`). Core code must work with an empty CMS and an empty
  catalog.
- **Adapters stay neutral**: nothing outside `Content/Umbraco` and `Search/Meilisearch` knows about Umbraco or
  Meilisearch; the web knows only the API contract.
- **Caching**: there is no shared cache; pages are rendered per request. Per-visitor pages and endpoints send
  `Cache-Control: no-store`. Pages still render nothing per visitor (cart, checkout, the cart and session cookies, the
  signed-in customer): the header's cart count and mini cart (`MiniCart.astro`) and account menu (`AccountMenu.astro`)
  are fetched in the browser from `/api/cart` and `/api/me` (`no-store`), never rendered server-side.
- **Commerce calls are not idempotent**: the nopCommerce client retries GETs only. Never add retries to cart or checkout
  calls.
- **Design scale**: spacing, sizes, type, radii and widths are Fibonacci steps named by px (`p-13`, `text-21`,
  `rounded-5`, `max-w-610`; see README "UI components"). Tailwind's default steps (`p-4`, `text-sm`, `rounded-lg`)
  do not exist; use `cn`/`tv` from `@/lib/utils`.
- **Style**: match the surrounding code (comment density, naming, file-scoped namespaces, records for contracts).
  Keep changes minimal; no new dependencies for a few lines of code.
- **Chat**: the assistant reads the site only through the ports (`ISearchIndex`, `IProductIndex`), never an adapter, and
  is optional: without `ConnectionStrings__chat` the API starts and `/api/chat` answers 503. Never make the API or web
  wait for the `ollama` resource.
- **Persistent containers** (sql, meilisearch, seq, keycloak) and the commerce volumes hold local data; do not
  remove them or their volumes without asking.
- Aspire-specific agent skills live in `.agents/skills` (orchestration, monitoring, deployment).
