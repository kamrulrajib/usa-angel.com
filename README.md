# USA Angel AI Content Studio

A nopCommerce 5.00 plugin that researches, writes, checks, schedules and publishes blog posts, buying guides, comparisons and news for usa-angel.com, using OpenAI and/or Google Gemini. It publishes through nopCommerce's own blog and News plugin, adds only its own `Aics*` tables, and changes no core file.

* Review & approval mode by default. In fully autonomous mode, articles that fail fact-checking, source, quality or originality checks are still held for an editor.
* Runs in a background worker with a database job queue: no AI work inside page requests.
* Admin: dashboard, topic research, blog & news studio with editor, drag-and-drop calendar, sources, jobs & logs, analytics, settings.

| Document | Contents |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Audit findings, architecture, safeguards, database changes, phased plan and status, what was tested |
| [docs/INSTALL.md](docs/INSTALL.md) | Site-specific checks, build, staging and production rollout, IIS settings, configuration, operations, troubleshooting |
| [sql/AIContentStudio_SqlServer_reference.sql](sql/AIContentStudio_SqlServer_reference.sql) | The exact tables the plugin creates, for DBA review (the plugin creates them itself) |

Source: `src/Plugins/Nop.Plugin.Misc.AIContentStudio`.
