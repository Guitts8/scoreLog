// Renders the leaderboard. Every value from the API goes through textContent, never innerHTML:
// even if a malicious name ever got past server-side validation, the browser would show it as text.
"use strict";

const LIMIT = 50;
const REFRESH_MS = 30_000;

function cell(text, className) {
  const td = document.createElement("td");
  td.textContent = text;
  if (className) td.className = className;
  return td;
}

function formatUtc(iso) {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? "–" : date.toISOString().slice(0, 16).replace("T", " ");
}

function formatScore(value) {
  return Number(value).toLocaleString("en-US");
}

function showStatus(rows, message) {
  const tr = document.createElement("tr");
  const td = cell(message, "status");
  td.colSpan = 4;
  tr.append(td);
  rows.replaceChildren(tr);
}

async function load() {
  const rows = document.getElementById("rows");
  try {
    const response = await fetch(`/leaderboard?limit=${LIMIT}`, { headers: { Accept: "application/json" } });
    if (!response.ok) {
      showStatus(rows, response.status === 429 ? "Too many requests. Retrying shortly." : `Could not load (HTTP ${response.status}).`);
      return;
    }

    const entries = await response.json();
    if (entries.length === 0) {
      showStatus(rows, "No scores yet.");
    } else {
      rows.replaceChildren(...entries.map((entry) => {
        const tr = document.createElement("tr");
        tr.append(
          cell(String(entry.rank), "mono num-col"),
          cell(entry.playerName),
          cell(formatScore(entry.score), "mono num-col"),
          cell(formatUtc(entry.achievedAt), "mono"));
        return tr;
      }));
    }

    document.getElementById("meta-count").textContent = String(entries.length);
    document.getElementById("meta-top").textContent = entries.length > 0 ? formatScore(entries[0].score) : "–";
    document.getElementById("meta-updated").textContent = formatUtc(new Date().toISOString());
  } catch {
    showStatus(rows, "Could not reach the server.");
  }
}

document.addEventListener("DOMContentLoaded", () => {
  load();
  setInterval(load, REFRESH_MS);
});
