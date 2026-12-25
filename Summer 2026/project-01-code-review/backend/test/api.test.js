// The API from the outside: accounts, snippets and comments, with a real PostgreSQL behind it.

const { test, before, after } = require("node:test");
const assert = require("node:assert/strict");
const jwt = require("jsonwebtoken");
const { startServer } = require("./server");

let app, anna, omar;

before(async () => {
  app = await startServer();
  anna = await app.signUp("Anna");
  omar = await app.signUp("Omar");
});
after(() => app.stop());

const post = (address, body, token) => app.send("POST", address, { body, token });
const get = (address, token) => app.send("GET", address, { token });

async function newSnippet(person = anna) {
  return (await post("/api/snippets", { code: "a\nb\nc" }, person.token)).body;
}
async function commentsOn(snippet) {
  return (await get(`/api/snippets/${snippet.share_id}`)).body.comments;
}

// Accounts

test("a new account gets a token that works, and the password never comes back", async () => {
  const res = await post("/api/auth/register", { name: " Lina ", email: " Lina@Example.com ", password: "123456" });
  assert.equal(res.status, 201);
  assert.deepEqual(res.body.user, { id: res.body.user.id, email: "lina@example.com", name: "Lina" });
  assert.equal((await get("/api/snippets", res.body.token)).status, 200);
});

test("an email can only be used once, whatever its capitals", async () => {
  const res = await post("/api/auth/register", { name: "Anna 2", email: "ANNA@example.com", password: "123456" });
  assert.equal(res.status, 409);
});

test("sign up says no to missing, short and strange values", async () => {
  const good = { name: "Sam", email: "sam@example.com", password: "123456" };
  for (const bad of [{ name: "" }, { email: undefined }, { password: "12345" }, { email: {} }, { password: 123456 }]) {
    const res = await post("/api/auth/register", { ...good, ...bad });
    assert.equal(res.status, 400, JSON.stringify(bad));
  }
});

test("log in works with the right password only", async () => {
  const right = await post("/api/auth/login", { email: "Anna@example.com", password: "a good password" });
  assert.equal(right.status, 200);
  assert.equal((await get("/api/snippets", right.body.token)).status, 200);

  // The same answer for both, so nobody can find out which emails have an account
  const wrongPassword = await post("/api/auth/login", { email: "anna@example.com", password: "a bad password" });
  const unknownEmail = await post("/api/auth/login", { email: "nobody@example.com", password: "a good password" });
  assert.equal(wrongPassword.status, 401);
  assert.deepEqual(unknownEmail, wrongPassword);

  assert.equal((await post("/api/auth/login", { email: ["anna@example.com"], password: "x" })).status, 400);
});

test("everything that belongs to an account needs a real token", async () => {
  const user = { id: anna.user.id, email: anna.user.email, name: "Anna" };
  const tokens = {
    missing: undefined,
    nonsense: "abc",
    "signed with another secret": jwt.sign(user, "another secret"),
    "not signed": jwt.sign(user, null, { algorithm: "none" }),
    "too old": jwt.sign(user, app.secret, { expiresIn: -1 }),
  };
  for (const [kind, token] of Object.entries(tokens)) {
    const answers = [
      await get("/api/snippets", token),
      await post("/api/snippets", { code: "x" }, token),
      await post("/api/comments", { snippet_id: 1, line_number: 1, body: "x" }, token),
      await app.send("DELETE", "/api/comments/1", { token }),
    ];
    assert.deepEqual(answers.map((res) => res.status), [401, 401, 401, 401], kind);
  }
});

// Snippets

test("anyone with the link sees the code exactly as it was written", async () => {
  const code = "if (a < b && c > d) {\n\treturn `<script>alert('hi')</script>`; // åäö ✓\n}\n";
  const made = await post("/api/snippets", { title: " Check this ", language: "javascript", code }, anna.token);
  assert.equal(made.status, 201);

  const seen = await get(`/api/snippets/${made.body.share_id}`);
  assert.equal(seen.status, 200);
  assert.equal(seen.body.snippet.code, code);
  assert.equal(seen.body.snippet.title, "Check this");
  assert.equal(seen.body.snippet.author_name, "Anna");
  assert.doesNotMatch(JSON.stringify(seen.body), /anna@example\.com/);
});

test("a link that doesn't exist is not found", async () => {
  assert.equal((await get("/api/snippets/nothing1")).status, 404);
});

test("code has to be text, not empty and not too long", async () => {
  const status = async (body) => (await post("/api/snippets", body, anna.token)).status;
  assert.equal(await status({ code: "x".repeat(500_000) }), 201);
  assert.equal(await status({ code: "x".repeat(500_001) }), 400);
  assert.equal(await status({ code: " \n " }), 400);
  assert.equal(await status({ code: 42 }), 400);
  assert.equal(await status({ code: "x", title: {} }), 400);
  assert.equal(await status({ code: "x", language: 7 }), 400);
});

test("the list shows only your own snippets, with the number of comments", async () => {
  const sara = await app.signUp("Sara");
  const snippet = await newSnippet(sara);
  await post("/api/comments", { snippet_id: snippet.id, line_number: 1, body: "one" }, omar.token);
  await post("/api/comments", { snippet_id: snippet.id, line_number: 2, body: "two" }, sara.token);

  const list = (await get("/api/snippets", sara.token)).body;
  assert.deepEqual(list.map((s) => [s.share_id, s.comment_count]), [[snippet.share_id, "2"]]);
});

// Comments

test("a comment is saved on its line with the name of who wrote it", async () => {
  const snippet = await newSnippet();
  const res = await post("/api/comments", { snippet_share_id: snippet.share_id, line_number: 2, body: " Why? " }, omar.token);
  assert.equal(res.status, 201);

  const [comment] = await commentsOn(snippet);
  assert.equal(comment.line_number, 2);
  assert.equal(comment.body, "Why?");
  assert.equal(comment.author_name, "Omar");
});

test("a reply has to answer a comment on the same snippet", async () => {
  const [here, elsewhere] = [await newSnippet(), await newSnippet()];
  const first = (await post("/api/comments", { snippet_id: here.id, line_number: 1, body: "Why?" }, omar.token)).body;
  const reply = { line_number: 1, body: "Because", parent_id: first.id };

  assert.equal((await post("/api/comments", { ...reply, snippet_id: here.id }, anna.token)).status, 201);
  assert.equal((await post("/api/comments", { ...reply, snippet_id: elsewhere.id }, anna.token)).status, 400);
  assert.deepEqual((await commentsOn(here)).map((c) => c.parent_id), [null, first.id]);
  assert.deepEqual(await commentsOn(elsewhere), []);
});

test("bad comments are turned down and not saved", async () => {
  const snippet = await newSnippet();
  const good = { snippet_id: snippet.id, line_number: 1, body: "x" };
  const bad = [
    [400, { line_number: 0 }],
    [400, { line_number: 1.5 }],
    [400, { line_number: "1" }],
    [400, { line_number: 3_000_000_000 }], // too big for the database
    [400, { body: "  " }],
    [400, { body: "x".repeat(10_001) }],
    [400, { parent_id: "1" }],
    [404, { snippet_id: 2_000_000_000 }],
    [404, { snippet_id: {} }],
    [404, { snippet_share_id: "nothing1" }],
  ];
  for (const [status, change] of bad) {
    const res = await post("/api/comments", { ...good, ...change }, omar.token);
    assert.equal(res.status, status, JSON.stringify(change).slice(0, 60));
  }
  assert.deepEqual(await commentsOn(snippet), []);
});

test("you can delete your own comment, and nobody else's", async () => {
  const snippet = await newSnippet();
  const { id } = (await post("/api/comments", { snippet_id: snippet.id, line_number: 1, body: "Oops" }, omar.token)).body;

  // Anna owns the snippet, but the comment is Omar's
  assert.equal((await app.send("DELETE", `/api/comments/${id}`, { token: anna.token })).status, 404);
  assert.equal((await commentsOn(snippet)).length, 1);

  assert.equal((await app.send("DELETE", `/api/comments/${id}`, { token: omar.token })).status, 200);
  assert.deepEqual(await commentsOn(snippet), []);
  assert.equal((await app.send("DELETE", "/api/comments/abc", { token: omar.token })).status, 404);
});

test("text that looks like SQL is only text", async () => {
  const text = "'); DROP TABLE comments; --";
  const snippet = (await post("/api/snippets", { code: text, title: text }, anna.token)).body;
  await post("/api/comments", { snippet_id: snippet.id, line_number: 1, body: text }, omar.token);

  assert.equal((await commentsOn(snippet))[0].body, text);
  assert.equal((await get(`/api/snippets/${encodeURIComponent("' OR '1'='1")}`)).status, 404);
  assert.equal((await post("/api/auth/login", { email: "' OR 1=1 --", password: "x" })).status, 401);
});

// The server itself

test("broken requests get a clear answer", async () => {
  assert.equal((await post("/api/auth/login", "{not json")).status, 400);
  assert.equal((await post("/api/snippets", { code: "x".repeat(3_000_000) }, anna.token)).status, 413);
  assert.equal((await get("/api/nothing")).status, 404);
  assert.equal((await get("/health")).body.status, "ok");
});

test("none of this made the server report an error", () => {
  assert.equal(app.errors(), "");
});
