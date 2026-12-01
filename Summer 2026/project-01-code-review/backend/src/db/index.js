// Database connection using the `pg` package
// I use a connection pool so multiple requests don't block each other
// Pool automatically manages connections — I don't have to open/close manually

const fs = require("fs");
const path = require("path");
const { Pool } = require("pg");

const pool = new Pool({
  connectionString: process.env.DATABASE_URL,
  // Local databases have no SSL. In production the certificate is checked.
  ssl: process.env.NODE_ENV === "production",
  max: 5,
  connectionTimeoutMillis: 15000, // a sleeping free database needs a moment to wake up
});

// The database closes idle connections when it goes to sleep. Without this handler
// that counts as an uncaught error and stops the whole server.
pool.on("error", (err) => console.error("Lost an idle database connection:", err.message));

async function setup() {
  await pool.query(fs.readFileSync(path.join(__dirname, "schema.sql"), "utf8"));
  console.log("Connected to PostgreSQL");
}

// I export just the query function so routes never touch the pool directly
// This way I can swap the DB layer later without touching route files
module.exports = {
  query: (text, params) => pool.query(text, params),
  setup,
};
