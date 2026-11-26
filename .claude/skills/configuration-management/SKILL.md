---
name: configuration-management
description: Guidelines for managing configuration settings between appsettings.json and User Secrets in MobileGnollHackLogger and Overseer projects, including handling missing settings via ConfigHealthService, AdminAlertService, and admin-alerts component, and the rule that a deployment never carries appsettings.json or web.config to a server, so a new or changed setting reaches a server only by hand.
---

The full skill lives in this repository's tool-neutral agent directory (`.agents/`),
which is shared with other AI coding agents. This file is only a pointer.

Read `.agents/skills/configuration_management/SKILL.md` (path relative to the repository root) in full
before proceeding, and follow it. Any `references/` files it links are relative to that
same directory.
