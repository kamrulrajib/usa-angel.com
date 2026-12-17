# Installing and running the AI Content Studio

Follow the steps in order, on **staging first**. Nothing in the studio publishes until you start automation or approve an article, and it adds only its own tables, so installing it does not change the live site.

## 1. Requirements

* nopCommerce **5.00.x** (built and tested against 5.00.2), .NET 10.
* SQL Server login used by the site must be able to create tables and indexes at install time (as for nopCommerce upgrades).
* An OpenAI API key and/or a Google Gemini API key.
* Optional: the nopCommerce **News** plugin (`Misc.News`) for the news section; a Google Cloud service account for Search Console / GA4.
* Outbound HTTPS from the web server to:
  `api.openai.com`, `generativelanguage.googleapis.com`, `oauth2.googleapis.com`, `searchconsole.googleapis.com`, `analyticsdata.googleapis.com`, `vertexaisearch.cloud.google.com` (Gemini search result links), and the public websites and feeds you use as sources.

## 2. Site-specific checks (USA Angel's own customisations)

The studio was tested on a standard nopCommerce 5.00.2 store. Check these against the USA Angel code and theme on staging:

1. **Theme widget zones.** The theme must render `head_html_tag` (structured data), `blogpost_page_before_comments` (product cards) and `body_end_html_tag_before` (view counter). Default theme templates do; a customised `BlogPost.cshtml` might not.
2. **Product box partial.** Product cards use the theme's `_ProductBox` partial view, so they look like the rest of the store. Check they look right under a blog post.
3. **Existing SEO/structured-data plugins.** If another plugin already outputs `BlogPosting`/`NewsArticle` JSON-LD for blog pages, turn off *Structured data* in the studio settings to avoid duplicates.
4. **Customised blog or news code.** If the blog or news services were changed, publish one test article on staging and check the post, its URL, the sitemap and the RSS feed.
5. **Content-Security-Policy.** The view counter is a small inline script that posts to `/aics/track`. If the site sends a strict CSP header, allow it or turn off tracking (views then come only from GA4).
6. **Caching / CDN.** Blog pages cached by a CDN still count views (the beacon is a separate POST), but newly published posts appear only after the CDN cache expires.
7. **Multiple stores or languages.** The studio publishes to one store and one language (settings). Blog posts are not store-limited by nopCommerce; check that this is what you want.

## 3. Build

1. Copy `src/Plugins/Nop.Plugin.Misc.AIContentStudio` into the `src/Plugins` folder of the USA Angel nopCommerce solution.
2. Add the project to `NopCommerce.sln` (Solution Folder *Plugins*).
3. Build in Release:

```bash
dotnet build src/Plugins/Nop.Plugin.Misc.AIContentStudio/Nop.Plugin.Misc.AIContentStudio.csproj -c Release
```

The output goes to `src/Presentation/Nop.Web/Plugins/Misc.AIContentStudio`. When you publish Nop.Web, that folder is included like every other plugin. The project references `Nop.Web` and the News plugin project only to compile; their DLLs are not copied into the plugin folder.

## 4. Deploy to staging

1. **Back up** the staging database and site folder.
2. Copy the built `Plugins/Misc.AIContentStudio` folder into the site's `Plugins` folder.
3. Restart the site (recycle the app pool).
4. Admin > Configuration > **Local plugins** > *AI Content Studio* > **Install**, then restart when nopCommerce asks.
5. A new admin menu **AI Content Studio** appears after *Content management*. The dashboard shows *Automation: Off*, mode *Review & approval*.

What installation does: creates the 12 `Aics*` tables (see `sql/AIContentStudio_SqlServer_reference.sql`), saves default settings, adds four permissions for Administrators, and enables the studio's widget.

## 5. IIS settings (required for scheduling)

The studio does its work in a background service inside the site. IIS must keep the site running, or nothing happens between visits:

| Setting | Where | Value |
|---|---|---|
| Start mode | Application pool > Advanced settings | `AlwaysRunning` |
| Idle time-out (minutes) | Application pool > Advanced settings | `0` |
| Preload enabled | Site > Advanced settings | `True` |
| Application Initialization | Windows feature *Web Server > Application Development* | Installed |

Recycling the app pool is fine: interrupted jobs are taken over again after their lease expires (default 20 minutes). Running several web servers against one database is also fine: jobs are leased atomically and the planner runs on one server at a time.

## 6. Configure

Admin > AI Content Studio > **Settings**.

1. **AI providers.** Paste the OpenAI and/or Gemini key and save. Keys are encrypted with the store's encryption key (`appsettings.json` > `EncryptionKey`); if that key changes, re-enter them. Click **Test OpenAI** / **Test Gemini**.
2. **Model names.** Defaults: `gpt-5`, `gpt-5-mini`, `gpt-image-1`, `gemini-2.5-pro`, `gemini-2.5-flash`, `imagen-4.0-generate-001`. Check them against the models available on your accounts.
3. **Which provider does what.** Default: Gemini researches and evaluates, OpenAI writes, edits and makes images. Using a different provider for evaluation than for writing gives a more independent fact-check. Fallback to the other provider is on.
4. **Spending limits and price table.** Defaults: $100/month, $10/day, $2/article. The price table is only used for estimates and limits; **update it from the providers' current price pages**, your invoice is what counts. Unknown models are counted at the highest listed price.
5. **Calendar.** Default 3 blog posts, 2 news and 1 buying guide or comparison a week, Mon–Fri at 09:00 and 14:00 Eastern, at least 4 hours between posts, at most 4 articles per category per month. A warning appears if the targets cannot fit the days and times.
6. **Quality gates.** Defaults: quality 75, fact-check 85, originality 80, SEO 70, 900 words (blog) / 350 (news), 2 verified sources for news, news sources at most 10 days old.
7. **Publishing.** Store, language, byline, AI disclosure text, brand voice, comments on/off.
8. **E-mail notifications.** Enter addresses for critical failures and articles waiting for review. Mail goes through the store's default e-mail account.
9. **Sources** page: add trusted feeds and newsrooms (manufacturers, standards bodies, government agencies, trade press) and block domains you never want cited. News needs feeds: without recent headlines from your sources, the studio does not propose news.
10. **Google (optional).** Create a service account in Google Cloud, enable the *Search Console API* and *Google Analytics Data API*, add the service account e-mail as a *restricted user* in Search Console and a *Viewer* in GA4, then paste its JSON key and enter the Search Console property (`sc-domain:usa-angel.com` or `https://usa-angel.com/`) and the GA4 property id.
11. **Permissions.** Customers > Access control list: give editors *AI Content Studio. Manage content*, and only senior editors *Publish* and *Settings*.

## 7. Trial on staging

1. Keep **Review & approval** mode. On **Topics**, run *Research* for one category, approve a topic, click *Write now*.
2. Open the article when it is ready (Blog & News studio). Read the checks, sources, unsupported claims and preview. Edit if needed, then *Publish now*.
3. Check the published post on the site: text, image, product cards, links, the source list, and the page source (JSON-LD). Check the jobs page for errors and the dashboard for cost.
4. Then **Start automation** from the dashboard and watch a week of calendar output, still in review mode.

## 8. Production

1. Back up the production database.
2. Deploy and install exactly as on staging, with automation off.
3. Copy settings from staging (keys must be re-entered: they are encrypted with each site's key).
4. Run in **Review & approval** mode for a few weeks. Switch to **Fully autonomous** only when editors rarely change what the studio produces. Articles that fail checks are held for review in either mode.

## 9. Day-to-day operation

* **Dashboard:** automation state and buttons, articles waiting for review, spend against budget, failed jobs, upcoming slots.
* **Pause** stops all background work immediately, including scheduled publishing. **Stop** turns automation off; articles you approved for a date are still published.
* **Jobs & logs:** retry or cancel jobs; dead-lettered jobs also send an e-mail. Completed jobs and logs older than the retention period (default 90 days) are purged once a day while automation is running.
* **Unpublish** hides a post from the site and keeps it, so it can be republished later.
* **Calendar:** drag articles or empty slots to another day (the time of day is kept); skip slots; add slots.
* **Analytics:** views and product clicks per article, Search Console and GA4 figures, AI cost per provider, model and task. These figures guide which categories and topics are chosen next; they are not a promise of rankings or traffic.

## 10. Updating and removing

* **Update:** replace the plugin folder and restart. Future versions add their own migrations; existing data is kept.
* **Uninstall:** Admin > Local plugins > Uninstall. Settings are removed; the `Aics*` tables and all published blog and news posts stay. To remove the tables too, use the commented `DROP` statement at the end of the SQL reference script.

## 11. Troubleshooting

| Symptom | Check |
|---|---|
| Nothing happens in the background | IIS settings in section 5; plugin installed; *Jobs & logs* for errors; the nopCommerce log (System > Log). The worker starts about 30 seconds after the site starts. |
| "No AI provider is configured" | Key saved? *Test* button result? Encryption key changed since the key was saved? |
| Articles are always held | Read the reasons in the editor. Common causes: too few verified sources (add feeds, or the research provider cannot reach the source sites), prices or stock in the text, fact-check below the threshold. |
| News never appears | News plugin installed and *Publish news* on? Feeds with recent items for the category? |
| Costs higher than expected | Price table out of date? Lower the weekly targets, choose cheaper models, turn off the SEO pass or images, or lower *Max output tokens per call*. The per-article and daily limits always cap the spend. |
| Product cards missing under posts | Theme does not render `blogpost_page_before_comments`, or the products are unpublished, hidden by ACL/store mapping or unavailable. |
