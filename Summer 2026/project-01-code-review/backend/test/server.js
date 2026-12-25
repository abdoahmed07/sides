// Starts the real server on an empty database, so the tests use the app the way a browser does.
// The database is made for this run and deleted afterwards. The app's own data is never touched.

const { spawn } = require("node:child_process");
const { randomBytes } = require("node:crypto");
const { once } = require("node:events");
const net = require("node:net");
const path = require("node:path");
const { Client } = require("pg");
const { io } = require("socket.io-client");

// Any PostgreSQL where this user may create databases. The default is the one in compose.yaml.
const POSTGRES = process.env.TEST_DATABASE_URL || "postgresql://postgres:postgres@localhost:5432/postgres";
const SECRET = "only-for-tests";

async function sql(text) {
  const client = new Client({ connectionString: POSTGRES });
  await client.connect().catch((err) => {
    throw new Error(`The tests need a PostgreSQL (${err.code}). "docker compose up -d db" starts one.`);
  });
  await client.query(text).finally(() => client.end());
}

function freePort() {
  return new Promise((resolve) => {
    const probe = net.createServer().listen(0, () => {
      const { port } = probe.address();
      probe.close(() => resolve(port));
    });
  });
}

async function startServer() {
  const database = `codereview_test_${randomBytes(4).toString("hex")}`;
  await sql(`CREATE DATABASE ${database}`);
  const databaseUrl = new URL(POSTGRES);
  databaseUrl.pathname = `/${database}`;

  const port = await freePort();
  const url = `http://localhost:${port}`;
  const child = spawn(process.execPath, [path.join(__dirname, "../src/index.js")], {
    env: { ...process.env, NODE_ENV: "test", PORT: port, DATABASE_URL: databaseUrl.href, JWT_SECRET: SECRET },
  });

  let errors = "";
  child.stderr.on("data", (text) => (errors += text));
  await new Promise((resolve, reject) => {
    child.stdout.on("data", (text) => String(text).includes("Connected to PostgreSQL") && resolve());
    child.on("exit", () => reject(new Error(`The server stopped: ${errors}`)));
  });

  async function send(method, address, { token, body } = {}) {
    const res = await fetch(url + address, {
      method,
      headers: { "Content-Type": "application/json", ...(token && { Authorization: `Bearer ${token}` }) },
      body: typeof body === "string" ? body : JSON.stringify(body),
    });
    return { status: res.status, body: await res.json() };
  }

  return {
    secret: SECRET,
    send,
    errors: () => errors,

    // A new account: { token, user }
    async signUp(name) {
      const body = { name, email: `${name.toLowerCase()}@example.com`, password: "a good password" };
      return (await send("POST", "/api/auth/register", { body })).body;
    },

    // A browser tab with a snippet open. It remembers what the server sends.
    async openTab(shareId, name) {
      const socket = io(url, { forceNew: true });
      const tab = { socket, comments: [], viewers: [] };
      socket.on("new_comment", (comment) => tab.comments.push(comment));
      socket.on("presence_update", ({ viewers }) => (tab.viewers = viewers.map((v) => v.name)));
      socket.emit("join_snippet", { shareId, user: { name } });
      await until(() => tab.viewers.includes(name));
      return tab;
    },

    async stop() {
      if (child.exitCode === null) {
        child.kill();
        await once(child, "exit");
      }
      await sql(`DROP DATABASE ${database} WITH (FORCE)`);
    },
  };
}

// Waits until something has happened, and fails after two seconds
async function until(check) {
  for (let tries = 0; !check(); tries++) {
    if (tries === 100) throw new Error(`Waited two seconds for: ${check}`);
    await new Promise((resolve) => setTimeout(resolve, 20));
  }
}

module.exports = { startServer, until };
