// Entry point — I wire up Express, Socket.io, and start the server here
// Everything comes together in this file, so I keep it clean and delegate
// actual route/socket logic to separate modules

const express = require("express");
const http = require("http");
const { Server } = require("socket.io");
const cors = require("cors");

const snippetRoutes = require("./routes/snippets");
const commentRoutes = require("./routes/comments");
const authRoutes = require("./routes/auth");
const { registerSocketHandlers } = require("./sockets/handlers");
const db = require("./db");

// Without a secret every login would fail, so stop early with a clear message
if (!process.env.JWT_SECRET || !process.env.DATABASE_URL) {
  console.error("Set JWT_SECRET and DATABASE_URL first, see .env.example");
  process.exit(1);
}

const app = express();
const server = http.createServer(app); // I need the raw http server so Socket.io can attach to it

// Allow requests from the frontend — in production I'll lock this down to the Vercel URL
const io = new Server(server, {
  cors: {
    origin: process.env.FRONTEND_URL || "http://localhost:5173",
    methods: ["GET", "POST"],
  },
});

// Standard middleware
app.use(cors({ origin: process.env.FRONTEND_URL || "http://localhost:5173" }));
// Snippets may be 500,000 characters, so the default limit of 100 KB is too small
app.use(express.json({ limit: "2mb" }));

// Routes
app.use("/api/auth", authRoutes);
app.use("/api/snippets", snippetRoutes);
app.use("/api/comments", commentRoutes);

// Health check for the host. It asks the database too, so "ok" means the app really works.
app.get("/health", async (req, res) => {
  try {
    await db.query("SELECT 1");
    res.json({ status: "ok", timestamp: new Date().toISOString() });
  } catch (err) {
    console.error("Health check failed:", err.message);
    res.status(503).json({ status: "no database" });
  }
});

// Always answer with JSON, so the frontend can show the message
app.use((req, res) => res.status(404).json({ error: "Not found" }));
app.use((err, req, res, next) => {
  if (res.headersSent) return next(err);
  if (err.type === "entity.too.large") return res.status(413).json({ error: "That is too large" });
  if (err.type === "entity.parse.failed") return res.status(400).json({ error: "Invalid JSON" });
  console.error("Unexpected error:", err);
  res.status(500).json({ error: "Something went wrong" });
});

// Attach io to app so routes can emit events via req.app.get("io")
app.set("io", io);

// Socket.io connection handling — I pass the io instance into a handler
// so I can keep all the socket logic in one place
registerSocketHandlers(io);

const PORT = process.env.PORT || 3000;
server.listen(PORT, () => {
  console.log(`Server running on port ${PORT}`);
});

// Create the tables on a new database. Safe to run every time.
db.setup().catch((err) => console.error("Could not set up the database:", err.message));
