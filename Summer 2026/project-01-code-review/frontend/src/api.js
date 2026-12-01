// Thin API wrapper — all fetch calls go through here
// I centralize this so I can easily change the base URL or add error handling in one place

// In dev, use relative paths — Vite proxy forwards /api → localhost:3000
// In production, set VITE_API_URL to the deployed backend URL
const BASE = import.meta.env.VITE_API_URL || "";

async function request(path, options = {}, token = null) {
  const headers = {
    "Content-Type": "application/json",
    ...(token ? { Authorization: `Bearer ${token}` } : {}),
    ...options.headers,
  };

  // The free server sleeps when nobody uses it, so the first answer can be slow or not JSON
  let res, data;
  try {
    res = await fetch(`${BASE}${path}`, { ...options, headers });
    data = await res.json();
  } catch {
    throw new Error("The server isn't answering. It may be waking up, try again in a minute.");
  }

  if (!res.ok) {
    // Throw with the server's error message so UI components can display it
    throw new Error(data.error || `Request failed: ${res.status}`);
  }

  return data;
}

// Called when the app opens, so the server is awake by the time it is needed
export function wakeServer() {
  fetch(`${BASE}/health`).catch(() => {});
}

export const api = {
  // Auth
  register: (body) => request("/api/auth/register", { method: "POST", body: JSON.stringify(body) }),
  login: (body) => request("/api/auth/login", { method: "POST", body: JSON.stringify(body) }),

  // Snippets
  createSnippet: (body, token) =>
    request("/api/snippets", { method: "POST", body: JSON.stringify(body) }, token),
  getSnippet: (shareId, token) => request(`/api/snippets/${shareId}`, {}, token),
  listSnippets: (token) => request("/api/snippets", {}, token),

  // Comments
  postComment: (body, token) =>
    request("/api/comments", { method: "POST", body: JSON.stringify(body) }, token),
  deleteComment: (id, token) =>
    request(`/api/comments/${id}`, { method: "DELETE" }, token),
};
