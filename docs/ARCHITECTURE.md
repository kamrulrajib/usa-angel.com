# USA Angel AI Content Studio: audit, architecture and plan

This document covers what was audited, how the studio is built, what it changes in the database, and the phased plan with its current status.

## 1. Audit

### What could and could not be audited

| Item | Status |
|---|---|
| USA Angel's own source code, custom plugins, theme | **Not available.** No repository was connected to this session and usa-angel.com could not be reached from it. |
| USA Angel's production database (8,000+ products) | **Not available.** Nothing was run against it. |
| nopCommerce 5.00 platform (source, schema, plugin system, blog/news, SEO, admin) | **Audited** from the official `release-5.00.2` source. |

Everything below about the platform was checked against the nopCommerce 5.00.2 code, and the plugin was installed and run on a real nopCommerce 5.00.2 store (see section 6). Before production, someone must check the plugin against USA Angel's own customisations: see "Site-specific checks" in [INSTALL.md](INSTALL.md).

### Platform findings that shaped the design

1. **Blog is core, News is a plugin.** In 5.00 the blog lives in `Nop.Services.Blogs` (`IBlogService`, table `BlogPost`). News moved to a plugin (`Nop.Plugin.Misc.News`, system name `Misc.News`, table `News`). The studio publishes through both services and simply skips news when the News plugin is not installed.
2. **Blog posts have no picture or author fields.** The featured image is a normal nopCommerce `Picture` (WebP), placed at the top of the post body; the byline goes in the structured data and the post footer. No core table is altered.
3. **The news item page has no widget zones**, so news sources, disclosure and image must be part of the body HTML. Blog posts have `blogpost_page_before_comments`, used for the live product cards.
4. **nopCommerce scheduled tasks run inside an HTTP request** (the scheduler POSTs to the site itself, with a timeout). That breaks the rule "never run long research or AI generation inside website HTTP requests". The studio therefore uses an ASP.NET Core `BackgroundService` with a database job queue (section 3.3).
5. **Core `ArtificialIntelligenceSettings`** (ChatGPT/Gemini keys for product descriptions) exist in 5.00. The studio keeps its own encrypted settings so the two features can use different keys, models and budgets.
6. **URLs:** blog and news slugs are stored in `UrlRecord` and served at the site root (`/{slug}`) by the generic route. The studio writes slugs through `IUrlRecordService`, so the existing SEO behaviour (uniqueness, redirects, sitemap) applies unchanged.
7. **Permissions:** 5.00 discovers `IPermissionConfigManager` implementations and maps permissions to customer roles. The studio adds four permissions (section 3.6).
8. **Data access:** nopCommerce supports SQL Server, MySQL and PostgreSQL through linq2db and FluentMigrator. The studio uses only the repository abstraction and FluentMigrator, so it works on SQL Server (production) and was tested on PostgreSQL.

## 2. What the studio does

```
 Topic research ──► Approve topic ──► Research & verify sources ──► Write ──► SEO pass ──► Independent evaluation
       ▲                (optional)            (public web, feeds,            (writing     (other provider
       │                                       AI web search)                 provider)    if configured)
       │                                                                                        │
 Search Console / GA4                                              Validation gate ◄────────────┘
 performance data                                         (facts, sources, originality, duplicates,
       ▲                                                    prices, word count, SEO, AI scores)
       │                                                         │ pass                │ fail
 Published post ◄── Publish (blog / news) ◄── Calendar slot ◄────┘                    Held for an editor
                         via nopCommerce services                                      (never auto-published)
```

### Modes

* **Review & approval (default):** everything waits for an editor. Articles that fail checks are marked *Held*, with the reasons.
* **Fully autonomous:** articles that pass every check are scheduled into the calendar and published on time. Anything that fails fact-checking, source validation, quality or originality checks is *Held* and never published automatically. In autonomous mode a held draft releases its calendar slot for **one** replacement attempt; if that one is held too, the slot is skipped, so a failing model cannot keep spending money.
* Automation is **off** after installation and is started from the dashboard. *Pause* stops everything, including publishing approved articles. *Stop* (automation off) stops AI work, but articles an editor approved for a date are still published at that time.

### Editorial safeguards (enforced in code, not only in prompts)

| Rule | How it is enforced |
|---|---|
| Never invent news, quotes, statistics, specs or sources | Prompts forbid it; every claim must cite a numbered source; the validator rejects citations to sources that were not fetched and verified; an independent evaluation lists unsupported claims, and any unsupported claim holds the article. News needs ≥ 2 verified sources (configurable) no older than the configured age. With no sources, blog posts may only give general guidance. |
| No invented prices, discounts or stock | Article text containing prices, discount wording or stock claims fails validation. Product cards under posts are rendered live by the theme, so they always show the store's current price and availability. Product links are written as tokens (`[[product:123\|text]]`) and resolved to real, published, store-visible products at publish time; unknown ids are removed. |
| No copying | Sources are stored as short excerpts plus URL. Generated text is compared with every source (8-word shingles); more than 8 % overlap fails. |
| No duplicates | Topic fingerprints and title similarity are checked at discovery; article text is compared with existing blog posts and studio articles (threshold configurable). Publishing also checks for an existing post with the same title. |
| Reporting vs. commentary | Each article has a kind (informational, factual summary, analysis, commentary), shown as a label on news. |
| Quality over quantity | Minimum quality, fact-check, originality and SEO scores (defaults 75/85/80/70), minimum word counts, limits per category per month, and a minimum gap between posts. |
| Unsafe HTML | Generated and edited HTML is sanitised with an allow-list (HtmlSanitizer); script, style, iframe, form and similar elements are removed with their content. |

## 3. Architecture

One nopCommerce plugin, `Nop.Plugin.Misc.AIContentStudio` (system name `Misc.AIContentStudio`). No core file is modified.

### 3.1 Projects and folders

```
src/Plugins/Nop.Plugin.Misc.AIContentStudio/
├─ AiContentStudioPlugin.cs        install/uninstall, widget zones
├─ AiContentStudioSettings.cs      all settings (ISettings, stored in the Setting table)
├─ Domain/                         12 entities and their enums
├─ Data/                           table builders and the FluentMigrator schema migration
├─ Infrastructure/                 DI registration (NopStartup), routes
├─ Services/
│  ├─ Ai/          provider abstraction (IAiProvider), OpenAI, Gemini, retries, fallback, usage and cost limits
│  ├─ Research/    safe web fetcher (robots.txt, SSRF protection, size limits), RSS/Atom, source verification, topic discovery
│  ├─ Catalog/     live categories, products and existing posts from the store database
│  ├─ Content/     prompts, generation workflow, validation gate, HTML processing, versions
│  ├─ Images/      image generation, crop/resize, WebP, nopCommerce Picture
│  ├─ Publishing/  blog (IBlogService) and news (News plugin) publishing, unpublishing
│  ├─ Scheduling/  job queue, leases, planner, background worker
│  ├─ Analytics/   on-site view/product-click counters, Search Console, GA4
│  └─ Common/      encryption of secrets, audit log, e-mail notifications, permissions, admin menu
├─ Admin/                          admin controller and view models
├─ Public/                         tracking endpoint (view and product-click beacons)
├─ Components/                     widgets: JSON-LD, product cards, tracking script
└─ Views/                          admin pages and widget views
```

### 3.2 AI providers

`IAiProvider` has two implementations (OpenAI, Gemini). Each task (research, writing, editing, SEO, evaluation, images) has its own provider setting, with optional fallback to the other provider. A third provider is one new class registered in `NopStartup`.

| Task | OpenAI | Gemini |
|---|---|---|
| Text (JSON) | Chat Completions, JSON mode | `generateContent`, JSON MIME type |
| Research with web search | Responses API + `web_search` tool (URL citations) | `generateContent` + Google Search grounding |
| Images | Images API (`gpt-image-1` by default) | Imagen `predict` |

Model names, base URLs, timeouts and prices are settings, because they change faster than code. Every call is recorded in `AicsAiUsage` with tokens, estimated cost and duration. Monthly, daily and per-article budgets are checked **before** each call; when a budget is reached, new AI work stops (publishing of finished articles continues) and an e-mail goes out.

### 3.3 Background processing (Windows/IIS)

* `ContentWorkerHostedService` (an ASP.NET Core `BackgroundService`) starts 30 s after the application, and only if the database and the plugin are installed.
* Work is a row in `AicsJob`. Workers **lease** a job with an atomic `UPDATE ... WHERE` (status, lease owner, lease expiry), so several web servers or overlapping app-pool recycles never run the same job twice. Long jobs renew their lease.
* Failed jobs retry with exponential back-off (4^attempt minutes), then move to dead-letter and trigger a critical e-mail for publish/generate jobs. Expired leases (crash, recycle) are recovered automatically.
* De-duplication keys prevent the same job from being queued twice.
* The planner runs every 5 minutes on one server (database lock row). It keeps the calendar filled, skips missed slots, queues due publications, tops up topics, and queues generation for slots inside the lead time (48 h; 12 h for news).
* While automation is off or paused the worker only runs jobs an editor started by hand (and editor-approved publications).
* IIS must keep the application running (see INSTALL.md): `startMode=AlwaysRunning`, preload enabled, idle time-out 0.

### 3.4 Publishing

* **Blog:** `IBlogService.InsertBlogPostAsync` / `UpdateBlogPostAsync`, slug via `IUrlRecordService`, language and store from settings, meta title/description/keywords, tags, comments setting.
* **News:** the News plugin's `NewsService`, same fields. If the News plugin is missing, news is not generated or published.
* The body is rendered at publish time: product tokens become UTM-tagged links, citations become footnote links, then FAQ, call to action, a dated source list (`rel="nofollow"`), and the AI disclosure.
* **Unpublish** hides the post (blog: end date; news: unpublished) and archives the article; nothing is deleted.
* **Structured data** (JSON-LD in `head_html_tag`): `BlogPosting` or `NewsArticle`, `BreadcrumbList`, and `FAQPage` when the article has an FAQ.

### 3.5 Research sources

* Admin-managed feeds and domains with a trust level (Blocked, Standard, Trusted, Official). Blocked domains are never used.
* AI web search results (OpenAI web search / Gemini grounding) are only candidates: each page is fetched and checked by the studio itself before it may be cited.
* The fetcher identifies itself (`USAAngelContentStudio/1.0`), obeys robots.txt (cached 12 h), follows at most 5 redirects, rejects private/loopback addresses, limits size (3 MB) and time (20 s), and stores only title, publisher, date and a short excerpt.
* Search Console queries (if connected) feed topic research. **Google Trends** has no generally available official API, so it is not used; this can be added if USA Angel gets access to an official Trends API.

### 3.6 Security

| Requirement | Implementation |
|---|---|
| Encrypted credentials | OpenAI/Gemini keys and the Google service-account JSON are encrypted with nopCommerce's `IEncryptionService` (the store's encryption key). They are write-only in the UI and never sent to the browser. |
| Role-based permissions | `AIContentStudio.View`, `.ManageContent`, `.Publish`, `.Settings`, granted to Administrators at install; assign them to other roles under Customers > Access control list. |
| Audit log | Every approval, rejection, edit, publish, override, unpublish and reschedule is recorded in `AicsApproval` with the customer id; settings changes go to the nopCommerce activity log. |
| Validation | All generated and edited HTML is sanitised; all admin POSTs use anti-forgery tokens; admin pages require admin access plus the specific permission. |
| SQL injection | Only parameterised LINQ through nopCommerce repositories; no SQL strings. |
| Keys in the frontend | None: all AI calls happen on the server in the background worker. |
| Spending limits | Monthly, daily and per-article budgets, checked before every call. |
| Outbound requests | SSRF protection on research fetching (public addresses only, http/https only). |

## 4. Database changes

Only **new** tables are added (all prefixed `Aics`); no existing table, column or row is altered. The plugin creates them itself on install (FluentMigrator); `sql/AIContentStudio_SqlServer_reference.sql` shows the exact SQL Server DDL for review.

| Table | Purpose |
|---|---|
| `AicsTopic` | Proposed and approved topics, scores, rationale, fingerprint |
| `AicsSourceFeed` | Feeds and domains with trust level |
| `AicsSource` | Fetched sources: URL (unique hash), title, publisher, dates, excerpt, verification |
| `AicsArticle` | Drafts and their SEO fields, scores, validation report, status, schedule, links to `BlogPost` / `News` |
| `AicsArticleSource` | Which sources an article cites, by number |
| `AicsArticleVersion` | Full version history (restore from the editor) |
| `AicsJob` | Background job queue with leases, retries, de-duplication |
| `AicsScheduleSlot` | The content calendar |
| `AicsAiUsage` | Every AI call: provider, model, task, tokens, estimated cost, success |
| `AicsAutomationLog` | Operational log (also mirrored to the nopCommerce log for warnings and errors) |
| `AicsApproval` | Audit trail of editorial decisions |
| `AicsArticlePerformance` | Daily views, product clicks, Search Console and GA4 figures per article |

Existing tables the studio **writes to through nopCommerce services**: `BlogPost`, `News`, `UrlRecord`, `Picture`/`PictureBinary`, `Setting`, `QueuedEmail`, `Log`, `ActivityLog`, `PermissionRecord`/mapping (install only).

## 5. Development plan and status

| Phase | Scope | Status |
|---|---|---|
| 0. Audit | Platform audit, architecture, schema | Done (platform); **USA Angel's own code and data still to be checked** |
| 1. Foundation | Plugin, schema migration, settings, permissions, admin menu, encryption, logging | Done, tested |
| 2. AI layer | OpenAI and Gemini providers, task routing, fallback, retries, usage and budgets | Done; tested against a mock API, **not yet against the real OpenAI/Gemini APIs** |
| 3. Research | Safe fetcher, feeds, source verification, topic discovery | Done; discovery tested with the mock; live fetching not tested here (network restrictions) |
| 4. Content | Prompts, generation, SEO pass, evaluation, validation gate, images, versions | Done, tested end to end with the mock |
| 5. Publishing | Blog and news publishing, unpublish, JSON-LD, product cards, tracking | Done; blog publishing tested; news publishing not yet exercised |
| 6. Scheduling | Queue, leases, planner, calendar, background worker | Done, tested (review and autonomous modes) |
| 7. Admin UI | Dashboard, topics, blog & news studio, editor, calendar (drag and drop), sources, jobs & logs, analytics, settings | Done; all pages load; main flows tested |
| 8. Analytics | On-site counters, Search Console, GA4, performance-weighted category choice | Counters tested; Google APIs **not tested** (no credentials) |
| 9. Staging | Install on a copy of production, real keys, small budget, review mode | **To do** (see INSTALL.md) |
| 10. Production | Gradual: review mode first, autonomous only after a few weeks of good results | **To do** |

Suggested next improvements: news-feed starter list per category, editor diff between versions, per-role notifications, a Google Trends source if an official API becomes available, and a third AI provider if wanted.

## 6. Testing done

* Builds against nopCommerce 5.00.2 (.NET 10) with no errors; all 14 Razor views compile.
* Installed with nopCommerce's own installer on a fresh 5.00.2 store with sample data (PostgreSQL 16): 12 tables, indexes and default settings created; automation off, review mode.
* Through the admin UI with a real browser (Playwright):
  * all eight studio pages load without server or script errors;
  * topic research → write → SEO pass → evaluation → image → *Pending review*, using a local stand-in for the OpenAI API;
  * held article: *Approve* disabled; *Publish anyway* publishes it and records the override in the audit log;
  * edit and republish of a live post; script/style injected into the body never reach the page;
  * editor approval for a date publishes the post through the background worker while automation is off;
  * autonomous mode: passing articles scheduled into slots, failing ones held with reasons, slot released for one replacement;
  * settings round-trip keeps unchanged fields and saved keys; keys never appear in the page; the calendar-capacity warning works.
* Public page: post renders with citation links, UTM product link, sources list, FAQ, live product card, `BlogPosting` + `BreadcrumbList` + `FAQPage` JSON-LD, and the view beacon is counted.

Bugs found and fixed during this testing: the article editor route was shadowed by nopCommerce's generic admin route; the settings form could reset fields missing from the form; the time-zone list could silently save the wrong zone when the server lists different time-zone ids; editor-approved articles waited for automation to be on and for the post-spacing rule; the planner lock could deadlock if two servers created it at once; the default publishing times could not fit the default weekly targets; removed `<script>` elements left their text behind.

**Not tested here:** real OpenAI/Gemini calls and prices, SQL Server, IIS hosting, live web research, Search Console/GA4, the News plugin publishing path, USA Angel's theme and customisations, and load with 8,000+ products.
