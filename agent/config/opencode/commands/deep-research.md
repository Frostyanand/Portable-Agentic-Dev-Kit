---
description: Deep multi-source live web research using deep_web_research, web_search, and web_fetch MCP tools
---
Perform thorough, multi-source web research on: $ARGUMENTS

Follow this workflow:
1. Break the topic into 2-4 focused search queries if needed, and call `deep_web_research` (or `web_search` + `web_fetch` for specific documentation URLs).
2. Read primary/authoritative sources (official docs, GitHub issues/releases, RFCs, benchmarks) rather than relying solely on search snippets. Use `web_fetch` with `offset` if a page is truncated (`has_more: true`).
3. Cross-check facts across at least 2 independent sources when possible.
4. Return a concise, well-structured synthesis citing exact URLs and distinguishing verified facts from inferences.
