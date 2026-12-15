"use strict";

(() => {
  const $ = (id) => document.getElementById(id);
  const maxFileBytes = 1024 * 1024;
  const maxScenarioBytes = 4 * 1024 * 1024;
  const statusLabels = {
    Running: "Läuft", Passed: "Bestanden", Failed: "Fehlgeschlagen",
    Error: "Fehler", Interrupted: "Unterbrochen"
  };
  let scenarioId = null;
  let steps = [];
  let dirty = false;
  let busy = false;
  let activeRun = null;
  let startUncertain = false;
  let startAttemptAt = 0;
  let runTimer = null;
  let viewVersion = 0;
  let runVersion = 0;
  let scenarioListVersion = 0;
  let runListVersion = 0;

  function message(text, error = false) {
    $("message").textContent = text;
    $("message").className = error ? "error" : "success";
  }

  function updateControls() {
    const locked = busy || Boolean(activeRun) || startUncertain;
    $("editor").disabled = locked;
    for (const id of ["new", "refresh", "scenario-select"]) $(id).disabled = locked;
    $("load").disabled = locked || !$("scenario-select").value;
    $("delete").disabled = locked || !scenarioId;
    $("save").disabled = locked || !dirty;
    $("start").disabled = locked || dirty || !scenarioId;
    $("run-select").disabled = busy || Boolean(activeRun) || startUncertain;
    $("refresh-runs").disabled = busy || !scenarioId;
    $("save-state").textContent = dirty
      ? "Ungespeicherte Änderungen – bitte vor dem Start speichern."
      : scenarioId ? "Gespeicherter Stand. Szenario-ID: " + scenarioId
        : "Neues, leeres Szenario.";
  }

  function markDirty() {
    dirty = true;
    updateControls();
  }

  async function request(url, options = {}) {
    let response;
    try {
      response = await fetch(url, { cache: "no-store", ...options });
    } catch {
      throw new Error("Netzwerkfehler: Keine bestätigte Serverantwort. Die Anfrage wird nicht automatisch wiederholt.");
    }
    let text;
    try { text = await response.text(); }
    catch { throw new Error("Netzwerkfehler beim Lesen der Antwort. Keine automatische Wiederholung."); }
    if (!response.ok) {
      let detail = text;
      try { const problem = JSON.parse(text); detail = problem.detail || problem.title || text; } catch { /* Plain-text error response. */ }
      const error = new Error("HTTP " + response.status + (detail ? ": " + detail : ""));
      error.status = response.status;
      throw error;
    }
    if (!text) return null;
    try { return JSON.parse(text); }
    catch { throw new Error("Ungültige JSON-Antwort des Servers."); }
  }

  function node(tag, text, className) {
    const element = document.createElement(tag);
    if (text !== undefined) element.textContent = text;
    if (className) element.className = className;
    return element;
  }

  function displayValue(value) {
    if (value === undefined) return "(nicht vorhanden)";
    return typeof value === "string" ? value : JSON.stringify(value, null, 2);
  }

  function jsonValue(text, label) {
    try { return JSON.parse(text); }
    catch { throw new Error(label + ": ungültiges JSON."); }
  }

  function validateMessage(text, label) {
    const value = jsonValue(text, label);
    const field = (name) => {
      if (!value || Array.isArray(value) || typeof value !== "object") return undefined;
      const keys = Object.keys(value).filter((key) => key.toLowerCase() === name);
      return keys.length === 1 ? { value: value[keys[0]] } : keys.length ? null : undefined;
    };
    const topic = field("topic");
    const payload = field("payload");
    const header = field("header");
    if (!topic || typeof topic.value !== "string" || !topic.value.trim()
      || !payload || !payload.value || Array.isArray(payload.value) || typeof payload.value !== "object"
      || header === null || (header && header.value !== null && (typeof header.value !== "string" || !header.value.trim()))) {
      throw new Error(label + ": Erwartet wird {\"Topic\":\"…\",\"header\":\"…\",\"payload\":{…}}; header ist optional.");
    }
  }

  function integer(value, min, max, label) {
    if (String(value).trim() === "") throw new Error(label + ": Bitte einen Wert eingeben.");
    const number = Number(value);
    if (!Number.isSafeInteger(number) || number < min || number > max) {
      throw new Error(label + ": Ganze Zahl von " + min + " bis " + max + " erforderlich.");
    }
    return number;
  }

  function httpUrl(value, label) {
    let url;
    try { url = new URL(value); } catch { throw new Error(label + ": Vollständige HTTP(S)-URL erforderlich."); }
    if (!["http:", "https:"].includes(url.protocol) || url.hash || url.username || url.password) {
      throw new Error(label + ": HTTP(S)-URL ohne Fragment oder Zugangsdaten erforderlich.");
    }
    return url;
  }

  function scenarioBody() {
    const name = $("name").value.trim();
    if (!name) throw new Error("Bitte einen Szenarionamen eingeben.");
    const gatewayUrl = $("gateway-url").value.trim();
    const gateway = httpUrl(gatewayUrl, "Gateway-URL");
    if (!gateway.pathname.endsWith("/v1/messages")) throw new Error("Die Gateway-URL muss mit /v1/messages enden.");
    const checkUrl = $("check-url").value.trim();
    httpUrl(checkUrl, "Prüf-URL");
    const ignoredPaths = $("ignored-paths").value.split(/\r?\n/).map((line) => line.trim()).filter(Boolean);
    if (ignoredPaths.some((path) => !path.startsWith("/") || /~(?![01])/.test(path))) {
      throw new Error("Ignorierte Pfade müssen RFC-6901-Pointer sein (z. B. /lastData; ~0 oder ~1 als Escape).");
    }
    if (!steps.length || steps.length > 100) throw new Error("Ein Szenario benötigt 1 bis 100 Nachrichtenschritte.");
    const validatedSteps = steps.map((step, index) => {
      const label = "Schritt " + (index + 1);
      if (!step.name.trim()) throw new Error(label + ": Name fehlt.");
      validateMessage(step.body, label);
      return {
        name: step.name.trim(), body: step.body,
        pauseAfterMs: integer(step.pauseAfterMs, 0, 60000, label + " Pause")
      };
    });
    const reference = $("reference").value;
    jsonValue(reference, "Referenz");
    const body = {
      name, gatewayUrl, checkUrl,
      waitBeforeCheckMs: integer($("wait").value, 0, 300000, "Wartezeit"),
      expectedStatusCode: integer($("expected-status").value, 100, 599, "HTTP-Status"),
      ignoredPaths, steps: validatedSteps, reference
    };
    if (new TextEncoder().encode(JSON.stringify(body)).length > maxScenarioBytes) {
      throw new Error("Das gesamte Szenario überschreitet 4 MiB.");
    }
    return body;
  }

  function renderSteps() {
    $("steps").replaceChildren();
    $("step-count").textContent = steps.length + " / 100";
    steps.forEach((step, index) => {
      const item = node("li");
      const fields = node("div", undefined, "step-fields");
      const nameLabel = node("label", "Schrittname");
      const name = node("input");
      name.value = step.name;
      name.required = true;
      name.addEventListener("input", () => { step.name = name.value; markDirty(); });
      nameLabel.append(name);
      const pauseLabel = node("label", "Pause nach Schritt (ms)");
      const pause = node("input");
      pause.type = "number";
      pause.min = "0";
      pause.max = "60000";
      pause.step = "1";
      pause.required = true;
      pause.value = step.pauseAfterMs;
      pause.addEventListener("input", () => { step.pauseAfterMs = pause.value; markDirty(); });
      pauseLabel.append(pause);
      fields.append(nameLabel, pauseLabel);
      for (const [label, offset] of [["Nach oben", -1], ["Nach unten", 1]]) {
        const button = node("button", label);
        button.type = "button";
        button.disabled = index + offset < 0 || index + offset >= steps.length;
        button.addEventListener("click", () => {
          [steps[index], steps[index + offset]] = [steps[index + offset], steps[index]];
          renderSteps();
          markDirty();
        });
        fields.append(button);
      }
      const remove = node("button", "Entfernen", "danger");
      remove.type = "button";
      remove.addEventListener("click", () => { steps.splice(index, 1); renderSteps(); markDirty(); });
      fields.append(remove);
      const details = node("details");
      details.append(node("summary", "Nachricht anzeigen"), node("pre", step.body));
      item.append(fields, details);
      $("steps").append(item);
    });
  }

  function applyScenario(scenario) {
    scenarioId = scenario.id || null;
    $("name").value = scenario.name || "";
    $("gateway-url").value = scenario.gatewayUrl || "";
    $("check-url").value = scenario.checkUrl || "";
    $("wait").value = scenario.waitBeforeCheckMs ?? 2000;
    $("expected-status").value = scenario.expectedStatusCode ?? 200;
    $("ignored-paths").value = (scenario.ignoredPaths || []).join("\n");
    $("reference").value = scenario.reference ?? "";
    steps = (scenario.steps || []).map((step) => ({ ...step }));
    dirty = false;
    renderSteps();
    updateControls();
  }

  async function refreshScenarios() {
    const version = ++scenarioListVersion;
    const list = await request("/api/scenarios");
    if (version !== scenarioListVersion) return;
    const selected = scenarioId || $("scenario-select").value;
    $("scenario-select").replaceChildren(new Option("Bitte auswählen", ""));
    for (const scenario of list) {
      $("scenario-select").append(new Option(scenario.name, scenario.id));
    }
    $("scenario-select").value = selected;
    updateControls();
  }

  function resetRun() {
    clearTimeout(runTimer);
    ++runVersion;
    ++runListVersion;
    $("run-select").replaceChildren(new Option("Noch kein Lauf", ""));
    $("resume-poll").hidden = true;
    $("run-status").textContent = "Noch kein Lauf ausgewählt.";
    $("progress").value = 0;
    $("run-error").textContent = "";
    $("step-results").replaceChildren();
    $("differences").replaceChildren();
    $("check-status").textContent = "Keine Prüfung vorhanden.";
    $("actual-response").textContent = "Noch nicht vorhanden.";
  }

  function renderRun(run) {
    const completed = (run.steps || []).length;
    const total = run.scenarioSnapshot?.steps?.length ?? steps.length;
    $("run-status").textContent = (statusLabels[run.status] || run.status)
      + " – " + (run.scenarioName || $("name").value) + " – " + completed + " / " + total
      + " Schritte mit Antwort"
      + (run.status === "Running"
        ? completed < total ? "; nächster/aktueller Schritt: " + (completed + 1) + " (ggf. Pause)."
          : "; Wartezeit / abschließender Prüf-GET."
        : ".");
    $("progress").max = Math.max(total, 1);
    $("progress").value = completed;
    $("run-error").textContent = run.error || "";
    $("step-results").replaceChildren();
    (run.steps || []).forEach((step, index) => {
      const details = node("details");
      details.append(node("summary", (index + 1) + ". " + step.name
        + (step.statusCode != null ? " – HTTP " + step.statusCode : "")
        + (step.error ? " – Fehler" : "")));
      if (step.error) details.append(node("p", step.error, "error"));
      details.append(node("pre", displayValue(step.response)));
      $("step-results").append(details);
    });
    $("differences").replaceChildren();
    for (const difference of run.differences || []) {
      const row = node("tr");
      row.append(node("td", difference.path === "" ? "(Wurzel)" : difference.path),
        node("td", displayValue(difference.expected)), node("td", displayValue(difference.actual)));
      $("differences").append(row);
    }
    $("check-status").textContent = (run.checkStatusCode != null ? "Prüf-GET: HTTP " + run.checkStatusCode + ". " : "")
      + ((run.differences || []).length ? run.differences.length + " strukturelle Abweichung(en)."
        : run.status === "Passed" ? "Keine strukturellen Abweichungen."
          : run.status === "Running" ? "Prüfung noch nicht abgeschlossen." : "Keine Abweichungen gemeldet; Laufstatus beachten.");
    $("actual-response").textContent = displayValue(run.actualResponse);
  }

  function watchRun(run) {
    clearTimeout(runTimer);
    const version = ++runVersion;
    renderRun(run);
    activeRun = run.status === "Running" ? run.id : null;
    $("resume-poll").hidden = true;
    updateControls();
    if (activeRun) runTimer = setTimeout(() => pollRun(run.id, version), 1000);
  }

  async function pollRun(id, version) {
    try {
      const run = await request("/api/runs/" + encodeURIComponent(id));
      if (version !== runVersion) return;
      watchRun(run);
    } catch (error) {
      if (version !== runVersion) return;
      message("Überwachung angehalten. Der Serverlauf kann weiterlaufen. " + error.message, true);
      $("resume-poll").hidden = false;
    }
  }

  async function refreshRuns(selectLatest = false) {
    if (!scenarioId) return;
    const id = scenarioId;
    const version = ++runListVersion;
    const previousRunVersion = runVersion;
    const list = await request("/api/runs?scenarioId=" + encodeURIComponent(id));
    if (version !== runListVersion || id !== scenarioId) return;
    const selected = $("run-select").value;
    $("run-select").replaceChildren(new Option("Lauf auswählen", ""));
    for (const run of list) {
      const date = run.startedAt ? new Date(run.startedAt).toLocaleString("de-DE") : "";
      $("run-select").append(new Option(date + " – " + (statusLabels[run.status] || run.status), run.id));
    }
    const running = list.find((run) => run.status === "Running");
    const chosen = activeRun ? list.find((run) => run.id === activeRun)
      : startUncertain ? running || list.find((run) => Date.parse(run.startedAt) >= startAttemptAt)
        : running || (selectLatest ? list[0] : list.find((run) => run.id === selected));
    if (chosen) {
      $("run-select").value = chosen.id;
      if (startUncertain) startUncertain = false;
      if (previousRunVersion === runVersion) watchRun(chosen);
    } else if (startUncertain) {
      message("Start weiterhin ungeklärt. Kein neuer Lauf bestätigt; Starts bleiben zum Schutz vor Doppelsendungen gesperrt. Serverprotokoll prüfen oder Läufe später erneut abrufen.", true);
    }
    updateControls();
  }

  async function action(operation) {
    if (busy) return;
    busy = true;
    updateControls();
    try { await operation(); }
    catch (error) { message(error.message, true); }
    finally { busy = false; updateControls(); }
  }

  function discardAllowed() {
    return !dirty || confirm("Ungespeicherte Änderungen verwerfen?");
  }

  $("scenario-form").addEventListener("input", markDirty);
  $("scenario-form").addEventListener("submit", (event) => {
    event.preventDefault();
    if (activeRun || startUncertain) return;
    action(async () => {
      const body = scenarioBody();
      const version = ++viewVersion;
      const saved = await request(scenarioId ? "/api/scenarios/" + encodeURIComponent(scenarioId) : "/api/scenarios", {
        method: scenarioId ? "PUT" : "POST",
        headers: { "Content-Type": "application/json" }, body: JSON.stringify(body)
      });
      if (version !== viewVersion) return;
      applyScenario(saved);
      message("Szenario in MongoDB gespeichert.");
      await refreshScenarios();
    });
  });
  $("scenario-select").addEventListener("change", updateControls);
  $("refresh").addEventListener("click", () => action(refreshScenarios));
  $("new").addEventListener("click", () => {
    if (busy || activeRun || startUncertain || !discardAllowed()) return;
    ++viewVersion;
    resetRun();
    applyScenario({});
    $("scenario-select").value = "";
    message("Neues Szenario.");
  });
  $("load").addEventListener("click", () => {
    if (!discardAllowed()) return;
    action(async () => {
      const version = ++viewVersion;
      const scenario = await request("/api/scenarios/" + encodeURIComponent($("scenario-select").value));
      if (version !== viewVersion) return;
      resetRun();
      applyScenario(scenario);
      message("Szenario geladen.");
      await refreshRuns(true);
    });
  });
  $("delete").addEventListener("click", () => {
    if (!scenarioId || !confirm("Gespeichertes Szenario „" + $("name").value + "“ wirklich löschen? Ungespeicherte Änderungen gehen verloren.")) return;
    action(async () => {
      await request("/api/scenarios/" + encodeURIComponent(scenarioId), { method: "DELETE" });
      ++viewVersion;
      resetRun();
      applyScenario({});
      message("Szenario gelöscht.");
      await refreshScenarios();
    });
  });
  $("step-files").addEventListener("change", () => {
    const files = Array.from($("step-files").files);
    action(async () => {
      try {
        if (steps.length + files.length > 100) throw new Error("Maximal 100 Schritte erlaubt.");
        const additions = [];
        for (const file of files) {
          if (file.size > maxFileBytes) throw new Error(file.name + ": Datei überschreitet 1 MiB.");
          const body = await file.text();
          validateMessage(body, file.name);
          additions.push({ name: file.name, body, pauseAfterMs: 0 });
        }
        steps.push(...additions);
        renderSteps();
        markDirty();
        message(additions.length + " Nachricht(en) hinzugefügt.");
      } finally { $("step-files").value = ""; }
    });
  });
  $("reference-file").addEventListener("change", () => {
    const file = $("reference-file").files[0];
    if (!file) return;
    action(async () => {
      try {
        if (file.size > maxFileBytes) throw new Error("Referenzdatei überschreitet 1 MiB.");
        const text = await file.text();
        jsonValue(text, "Referenzdatei");
        $("reference").value = text;
        markDirty();
        message("Referenz geladen. Änderungen noch speichern.");
      } finally { $("reference-file").value = ""; }
    });
  });
  $("start").addEventListener("click", () => {
    if (busy || dirty || !scenarioId || activeRun || startUncertain) return;
    action(async () => {
      startAttemptAt = Date.now();
      try {
        const run = await request("/api/scenarios/" + encodeURIComponent(scenarioId) + "/runs", { method: "POST" });
        $("run-select").replaceChildren(new Option("Aktueller Lauf", run.id));
        watchRun(run);
        message("Lauf gestartet. Keine automatische Wiederholung der Nachrichten.");
      } catch (error) {
        startUncertain = !error.status || error.status >= 500;
        throw new Error((startUncertain
          ? "Start nicht bestätigt; nicht erneut senden. Über „Läufe aktualisieren“ den Serverzustand prüfen. "
          : "Lauf nicht gestartet. Bei HTTP 409 ist bereits ein anderer Lauf aktiv. ") + error.message);
      }
    });
  });
  $("refresh-runs").addEventListener("click", () => action(() => refreshRuns(true)));
  $("run-select").addEventListener("change", () => {
    const id = $("run-select").value;
    if (id) action(async () => watchRun(await request("/api/runs/" + encodeURIComponent(id))));
  });
  $("resume-poll").addEventListener("click", () => {
    if (!activeRun) return;
    $("resume-poll").hidden = true;
    pollRun(activeRun, runVersion);
  });
  window.addEventListener("beforeunload", (event) => {
    if (dirty || activeRun || startUncertain) { event.preventDefault(); event.returnValue = ""; }
  });

  applyScenario({});
  action(refreshScenarios);
})();
