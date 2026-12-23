// The example review at /review/example, open to anyone without an account
// It's part of the page, so it opens at once, even when the free server is asleep
// The code is this app's own comment route, a bit shorter, from before the two bugs below were fixed

const code = `// POST /api/comments: save a comment on a line
router.post("/", requireAuth, async (req, res) => {
  const { snippet_id, snippet_share_id, line_number, body } = req.body;

  if (!line_number || !body?.trim()) {
    return res.status(400).json({ error: "Line number and body are required" });
  }

  try {
    let snippetId = snippet_id;
    if (!snippetId && snippet_share_id) {
      const found = await db.query("SELECT id FROM snippets WHERE share_id = $1", [snippet_share_id]);
      if (found.rows.length === 0) return res.status(404).json({ error: "Snippet not found" });
      snippetId = found.rows[0].id;
    }

    const result = await db.query(
      "INSERT INTO comments (snippet_id, user_id, line_number, body) VALUES ($1, $2, $3, $4) RETURNING *",
      [snippetId, req.user.id, line_number, body.trim()]
    );
    const newComment = { ...result.rows[0], author_name: req.user.name };

    // Show it to everyone who has this snippet open
    if (snippet_share_id) {
      getIo(req).to(\`snippet:\${snippet_share_id}\`).emit("new_comment", newComment);
    }

    res.status(201).json(newComment);
  } catch (err) {
    console.error("Post comment error:", err);
    res.status(500).json({ error: "Failed to post comment" });
  }
});`;

// The day of the fixes
const created_at = "2026-12-01T12:00:00Z";

export const example = {
  snippet: { id: "example", title: "Example: save a comment", code, language: "javascript" },
  comments: [
    {
      id: 1,
      line_number: 5,
      author_name: "Reviewer",
      body: "What if body is a number? Numbers have no trim(), so this line throws. It's outside the try, so nothing catches it and the whole server stops.",
      created_at,
    },
    { id: 2, parent_id: 1, line_number: 5, author_name: "Author", body: "Fixed. The route checks that body is text before it does anything else.", created_at },
    {
      id: 3,
      line_number: 10,
      author_name: "Reviewer",
      body: "The browser sends two ids, and nothing checks that they belong together. A comment can be saved on one snippet and shown on another.",
      created_at,
    },
    { id: 4, parent_id: 3, line_number: 10, author_name: "Author", body: "Fixed. The server looks up the snippet once and uses that one for both.", created_at },
  ],
};
