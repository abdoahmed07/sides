// The live part: people with the same snippet open see each other and each other's comments.

const { test, before, after } = require("node:test");
const assert = require("node:assert/strict");
const { startServer, until } = require("./server");

let app, anna, omar;
const tabs = [];

before(async () => {
  app = await startServer();
  anna = await app.signUp("Anna");
  omar = await app.signUp("Omar");
});
after(async () => {
  tabs.forEach((tab) => tab.socket.close());
  await app.stop();
});

async function newSnippet() {
  return (await app.send("POST", "/api/snippets", { body: { code: "a\nb" }, token: anna.token })).body;
}
async function open(snippet, name) {
  const tab = await app.openTab(snippet.share_id, name);
  tabs.push(tab);
  return tab;
}
function comment(snippet, body) {
  return app.send("POST", "/api/comments", { body: { snippet_id: snippet.id, line_number: 1, body }, token: omar.token });
}

test("a comment shows up for everyone on that snippet, and for nobody else", async () => {
  const [snippet, other] = [await newSnippet(), await newSnippet()];
  const annasTab = await open(snippet, "Anna");
  const omarsTab = await open(snippet, "Omar");
  const otherTab = await open(other, "Sara");

  await comment(snippet, "for this one");
  await comment(other, "for the other one");

  await until(() => annasTab.comments.length && omarsTab.comments.length && otherTab.comments.length);
  assert.deepEqual(annasTab.comments.map((c) => [c.body, c.author_name]), [["for this one", "Omar"]]);
  assert.deepEqual(omarsTab.comments, annasTab.comments);
  assert.deepEqual(otherTab.comments.map((c) => c.body), ["for the other one"]);
});

test("the list of viewers follows who comes and goes", async () => {
  const [snippet, other] = [await newSnippet(), await newSnippet()];
  const annasTab = await open(snippet, "Anna");
  const omarsTab = await open(snippet, "Omar");
  const sarasTab = await open(snippet, "Sara");
  await until(() => annasTab.viewers.length === 3);
  assert.deepEqual(annasTab.viewers, ["Anna", "Omar", "Sara"]);

  omarsTab.socket.close(); // closes the tab
  await until(() => annasTab.viewers.length === 2);
  sarasTab.socket.emit("join_snippet", { shareId: other.share_id }); // goes to another snippet
  await until(() => annasTab.viewers.length === 1);
  assert.deepEqual(annasTab.viewers, ["Anna"]);
});

test("strange messages don't stop the server", async () => {
  const snippet = await newSnippet();
  const tab = await open(snippet, "Anna");
  for (const message of [undefined, null, 5, "text", {}, { shareId: 7 }, { shareId: {}, user: null }]) {
    tab.socket.emit("join_snippet", message);
  }
  tab.socket.emit("leave_snippet");
  tab.socket.emit("leave_snippet");
  tab.socket.emit("join_snippet", { shareId: snippet.share_id, user: { name: "A".repeat(500) } });
  await until(() => tab.viewers[0]?.length === 80); // long names are cut

  await comment(snippet, "still here");
  await until(() => tab.comments.length === 1);
  assert.equal(app.errors(), "");
});
