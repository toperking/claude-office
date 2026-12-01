# C# migration preview

This is the first working slice of the Python-to-C# migration. The existing Next.js/PixiJS frontend is served from `frontend/out` by the ASP.NET Core server.

Build the frontend with `cd frontend && npm run build`, then run `dotnet run --project backend-dotnet/ClaudeOffice.Server.csproj`. Open <http://127.0.0.1:8000/>. Events can be posted to `/api/v1/events`; they are saved in `backend-dotnet/data/office.db` and broadcast on `/ws/{sessionId}`.

`hooks-dotnet` is a C# hook command that accepts a snake_case event name and Claude hook JSON on stdin. It sends events to the local C# backend. Its installation into Claude settings is intentionally deferred until the protocol and feature migration is complete.

Current coverage: health/status, basic event ingestion, session list, preferences, simple office state, per-session WebSocket, and static frontend hosting. The original Python backend remains the full-feature implementation. Replay, multi-floor and Command Center protocols, full event state machine, summaries, task tracking, Git status, API-key authorization, and hook installation are not yet ported. Do not replace the Python deployment with this preview for normal use.
