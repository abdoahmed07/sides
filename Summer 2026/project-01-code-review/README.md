# Real-time Code Review Tool

A collaborative web app for inline code commenting with live updates. Paste or upload code, share the link, and leave comments on specific lines. Comments appear instantly for everyone viewing the same snippet.

**Live demo:** [codereview-rho.vercel.app](https://codereview-rho.vercel.app). The [example review](https://codereview-rho.vercel.app/review/example) opens without an account.

## What it does

- Paste code or drag-and-drop a file, stored with a unique shareable URL
- Syntax highlighting via highlight.js for 18+ languages
- Click any line to leave an inline comment
- Comments appear live for all viewers with no refresh needed (Socket.io)
- Threaded replies in a collapsible sidebar
- Real-time "X people viewing" presence indicator
- JWT authentication so comments are attributed to your account
- Sign-in redirects back to the snippet you were viewing

## Tech stack

| Layer | Technology |
|-------|-----------|
| Backend | Node.js + Express |
| Database | PostgreSQL (Neon) |
| Real-time | Socket.io |
| Frontend | React + Vite |
| Styling | Tailwind CSS |
| Auth | JWT + bcryptjs |
| Deployment | Render (backend), Neon (database), Vercel (frontend) |

## Running locally

**Prerequisites:** Node.js 20+, and Docker or a PostgreSQL database (Neon free plan works)

With Docker, one command starts the backend and a database. Then go to step 2.

```bash
docker compose up   # backend on :3000
```

Without Docker:

```bash
# 1. Backend
cd backend
npm install

# Create a .env file:
# DATABASE_URL=postgresql://...your Neon or local postgres url...
# JWT_SECRET=any-random-string
# FRONTEND_URL=http://localhost:5174

# Apply the schema (one time)
psql $DATABASE_URL < src/db/schema.sql

# Start the server
npm run dev   # runs on :3000, loads .env automatically via --env-file
```

```bash
# 2. Frontend (new terminal)
cd frontend
npm install
npm run dev   # Vite proxies /api to :3000, open http://localhost:5174
```

> Note: Vite may start on port 5174 instead of 5173 if that port is taken.
> Update `FRONTEND_URL` in your backend `.env` to match whichever port it picks.

## Tests

19 tests start the real server on an empty PostgreSQL database and use it from the outside: accounts, snippets, comments, who may delete what, and people getting each other's comments live. The database is made for the run and deleted afterwards.

```bash
docker compose up -d db   # or set TEST_DATABASE_URL to a PostgreSQL where you may create databases
cd backend
npm install
npm test
```

GitHub runs them on every push that changes this app, builds the frontend and checks that the Docker image starts.

## Deployment

Free, and no card needed. The server sleeps after 15 minutes without visitors, so the first request can take about a minute. The database wakes up by itself.

**Database (Neon):**
1. Make a project on [neon.com](https://neon.com), region Frankfurt
2. Copy the connection string. The tables are created when the backend starts

**Backend (Render):**
1. New → Web Service → this GitHub repo. Instance type **Free**, region Frankfurt
2. Root directory: `Summer 2026/project-01-code-review/backend`
3. Build command `npm ci`, start command `npm start`, health check path `/health`
4. Variables: `DATABASE_URL` (from Neon), `JWT_SECRET` (a long random string), `FRONTEND_URL=https://codereview-rho.vercel.app`, `NODE_ENV=production`

**Frontend (Vercel):** set `VITE_API_URL` to the Render address (no slash at the end), then redeploy.

## Technical decisions I made

**Why Socket.io over SSE (Server-Sent Events):**
I needed bidirectional communication for the presence feature. The server needs to know when users join/leave rooms, so SSE (which is one-directional) doesn't cut it. Socket.io also handles reconnection automatically, which matters for a real-time app.

**Why JWT in memory instead of localStorage:**
Storing JWTs in localStorage makes XSS attacks more dangerous, since any malicious script can read it. In React state the token dies on refresh, but for this kind of app that's an acceptable trade-off. In production I'd use httpOnly cookies.

**Why `crypto.randomBytes` for share IDs:**
I originally used nanoid but it's ESM-only in v4+ which breaks CommonJS require. Node's built-in `crypto.randomBytes(6).toString('base64url')` gives the same 8-char URL-safe random ID with no dependency needed.

**Why bcryptjs instead of bcrypt:**
`bcrypt` requires native compilation (node-gyp) which breaks across platforms and in CI. `bcryptjs` is pure JavaScript with the same API, slightly slower but completely portable.

**Why Render + Vercel instead of one platform:**
Vercel's CDN is faster for static assets. Render runs a normal long-lived server, which WebSockets need, unlike serverless functions, which have timeouts that would kill Socket.io connections.

**Why relative API paths in the frontend:**
The frontend uses `fetch("/api/...")` with no hardcoded host. In dev, Vite's proxy forwards those to `:3000`. In production, `VITE_API_URL` is set to the backend address. This avoids CORS entirely in dev and makes the setup portable.
