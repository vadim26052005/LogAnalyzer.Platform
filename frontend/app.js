// Интерфейс веб-платформы LogAnalyzer: все данные получает от backend-платформы по HTTP (JSON).
(() => {
  const $ = (id) => document.getElementById(id);
  const params = new URLSearchParams(location.search);
  let BASE = (params.get("api") || safeGet("platformUrl") || window.PLATFORM_URL || "").replace(/\/+$/, "");

  function safeGet(k) { try { return localStorage.getItem(k); } catch { return null; } }
  function safeSet(k, v) { try { localStorage.setItem(k, v); } catch { /* без сохранения */ } }

  // ---------- общий вызов API с обработкой ошибок ----------
  async function call(method, path, body, timeoutMs = 60000) {
    const ctrl = new AbortController();
    const timer = setTimeout(() => ctrl.abort(), timeoutMs);
    const started = performance.now();
    try {
      const res = await fetch(BASE + path, {
        method,
        headers: body ? { "Content-Type": "application/json" } : {},
        body: body ? JSON.stringify(body) : undefined,
        signal: ctrl.signal
      });
      const text = await res.text();
      let data = null;
      try { data = text ? JSON.parse(text) : null; } catch { data = text; }
      return { ok: res.ok, status: res.status, data, ms: Math.round(performance.now() - started) };
    } catch (e) {
      const msg = e.name === "AbortError"
        ? "Платформа не ответила вовремя (таймаут)."
        : `Не удалось связаться с платформой (${BASE}). Проверьте адрес и что backend запущен.`;
      return { ok: false, status: 0, data: null, error: msg, ms: Math.round(performance.now() - started) };
    } finally {
      clearTimeout(timer);
    }
  }

  function banner(text, kind = "error") {
    const b = $("banner");
    if (!text) { b.className = "banner hidden"; return; }
    b.className = "banner " + kind;
    b.textContent = text;
  }

  const esc = (s) => String(s ?? "").replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  const pretty = (v) => v === null || v === undefined ? "—" : typeof v === "string" ? v : JSON.stringify(v, null, 2);

  // ---------- статус сервисов ----------
  function setNode(key, state, addr, msg) {
    const node = { platform: "node-platform", logAnalyzer: "node-api", partner: "node-partner" }[key];
    $(node).classList.remove("is-ok", "is-err", "is-skip");
    if (state !== "wait") $(node).classList.add(state === "ok" ? "is-ok" : state === "skip" ? "is-skip" : "is-err");
    $("dot-" + key).className = "dot " + ({ ok: "ok", skip: "", wait: "wait" }[state] ?? "err");
    if (addr !== undefined) $(key === "platform" ? "platform-addr" : "addr-" + key).textContent = addr || "адрес не задан";
    $(key === "platform" ? "platform-msg" : "msg-" + key).textContent = msg || "";
  }

  async function refreshStatus() {
    $("platformUrl").value = BASE;
    setNode("platform", "wait", BASE, "проверка…");
    const r = await call("GET", "/api/platform/status", null, 30000);
    if (!r.ok || !Array.isArray(r.data)) {
      setNode("platform", "err", BASE, r.error || `ответ ${r.status}`);
      setNode("logAnalyzer", "err", "", "нет связи с платформой");
      setNode("partner", "err", "", "нет связи с платформой");
      banner(r.error || `Платформа вернула ошибку ${r.status}.`);
      return;
    }
    banner(null);
    setNode("platform", "ok", BASE, `отвечает · ${r.ms} мс`);
    for (const s of r.data) {
      const state = !s.configured ? "skip" : s.available ? "ok" : "err";
      const msg = !s.configured ? "не подключён (адрес не задан)"
        : s.available ? `доступен · HTTP ${s.httpStatus} · ${s.durationMs} мс` : s.message;
      setNode(s.key, state, s.baseUrl, msg);
    }
  }

  // ---------- сценарий интеграции ----------
  function formData() {
    const f = $("analyzeForm");
    return {
      fileName: f.fileName.value.trim(),
      lgpFiles: f.lgpFiles.value.split(",").map((s) => s.trim()).filter(Boolean),
      dictionaryFile: f.dictionaryFile.value.trim(),
      format: f.format.value,
      notifyPartner: f.notifyPartner.checked
    };
  }

  async function run(body) {
    const btn = $("runBtn");
    btn.disabled = true; btn.textContent = "Выполняется…";
    banner(null);
    $("steps").innerHTML = '<li class="empty">Платформа выполняет запросы к сервисам…</li>';
    document.querySelectorAll(".edge").forEach((e) => e.classList.add("flowing"));
    const r = await call("POST", "/api/platform/analyze", body);
    document.querySelectorAll(".edge").forEach((e) => e.classList.remove("flowing"));
    btn.disabled = false; btn.textContent = "Запустить интеграцию";

    $("runMeta").textContent = `POST ${BASE}/api/platform/analyze → ${r.status || "нет ответа"} · ${r.ms} мс`;
    if (!r.data || typeof r.data !== "object") {
      banner(r.error || `Платформа вернула ${r.status}: ${pretty(r.data)}`);
      $("steps").innerHTML = `<li class="empty">${esc(r.error || "Нет данных")}</li>`;
      return;
    }
    if (r.data.error) {           // 400 от платформы
      banner(`Платформа: ${r.data.error}`);
      $("steps").innerHTML = `<li class="empty">${esc(r.data.error)}</li>`;
      return;
    }
    const res = r.data;
    banner(res.message, res.success && !res.partial ? "ok" : res.success ? "warn" : "error");
    renderSteps(res.steps || []);
    renderSummary(res, body);
  }

  function renderSteps(steps) {
    const ol = $("steps");
    ol.innerHTML = "";
    for (const s of steps) {
      const li = document.createElement("li");
      li.innerHTML = `
        <details class="step ${esc(s.status)}" ${s.status === "error" ? "open" : ""}>
          <summary>
            <span class="num">${s.step}</span>
            <span class="title"><b>${esc(s.name)}</b><small>${esc(s.service)} · ${esc(s.url)}</small></span>
            <span class="method ${esc(s.method)}">${esc(s.method)}</span>
            <span class="code">${s.httpStatus ? "HTTP " + s.httpStatus : s.status === "skipped" ? "пропущен" : "—"}</span>
            <span class="time">${s.durationMs} мс</span>
          </summary>
          ${s.message ? `<p class="msg">${esc(s.message)}</p>` : ""}
          <div class="io">
            <div><h4>Запрос</h4><pre class="json">${esc(pretty(s.request))}</pre></div>
            <div><h4>Ответ</h4><pre class="json">${esc(pretty(s.response))}</pre></div>
          </div>
        </details>`;
      ol.appendChild(li);
    }
    // подсветка схемы по результатам шагов
    const api = steps.filter((s) => s.service && s.service.startsWith("LogAnalyzer"));
    if (api.length) setNode("logAnalyzer", api.every((s) => s.status === "ok") ? "ok" : "err", undefined,
      api.every((s) => s.status === "ok") ? `${api.length} запроса выполнены` : api.find((s) => s.status === "error")?.message);
    const p = steps.find((s) => s.name.includes("одногруппника"));
    if (p) setNode("partner", p.status === "ok" ? "ok" : p.status === "skipped" ? "skip" : "err", undefined, p.message || (p.status === "ok" ? "данные приняты" : ""));
  }

  function renderSummary(res, body) {
    const s = res.summary || {};
    const done = res.steps?.some((x) => x.name.startsWith("Анализ"));
    $("severity").className = "badge " + (done ? s.severity : "muted");
    $("severity").textContent = done ? s.severity : "нет данных";
    $("k-events").textContent = done ? s.eventsCount : "—";
    $("k-errors").textContent = done ? s.errorCount : "—";
    $("k-warnings").textContent = done ? s.warningCount : "—";
    $("k-unproc").textContent = done ? s.unprocessedCount : "—";
    $("k-rate").textContent = done ? s.errorRate + "%" : "—";
    $("rateBar").style.width = done ? Math.min(100, s.errorRate) + "%" : "0%";
    $("recommendation").textContent = done ? s.recommendation : res.message;

    const p = res.steps?.find((x) => x.name.includes("одногруппника"));
    const pr = $("partnerResult");
    if (p) {
      pr.className = "partner " + (p.status === "ok" ? "ok" : p.status === "skipped" ? "skip" : "err");
      pr.innerHTML = p.status === "ok"
        ? `<b>API одногруппника принял данные</b> (HTTP ${p.httpStatus}).<pre class="json">${esc(pretty(s.partnerResponse))}</pre>`
        : `<b>API одногруппника:</b> ${esc(p.message || "данные не переданы")}`;
    } else pr.className = "partner hidden";

    const dl = $("downloads");
    if (s.reportId) {
      dl.className = "downloads";
      dl.innerHTML = ["csv", "html", "json"].map((f) =>
        `<a class="btn ghost" href="${BASE}/api/platform/reports/${s.reportId}/file?format=${f}" target="_blank" rel="noopener">Отчёт ${f.toUpperCase()}</a>`).join("");
    } else dl.className = "downloads hidden";

    const tb = $("errorsTable").tBodies[0];
    const rows = s.topErrors || [];
    tb.innerHTML = rows.length ? rows.map((e) => `<tr>
        <td>${esc((e.date || "").replace("T", " ").slice(0, 19))}</td><td>${esc(e.eventName)}</td>
        <td>${esc(e.computer)}</td><td>${esc(e.metadata)}</td><td>${esc(e.location)}</td></tr>`).join("")
      : `<tr><td colspan="5" class="empty">${done ? "Ошибок в архиве нет" : "Нет данных"}</td></tr>`;
  }

  // ---------- ручные запросы ----------
  async function getEvents(e) {
    e.preventDefault();
    const f = e.target;
    const q = new URLSearchParams();
    if (f.level.value) q.set("level", f.level.value);
    if (f.search.value.trim()) q.set("search", f.search.value.trim());
    const path = "/api/platform/events" + (q.toString() ? "?" + q : "");
    $("eventsOut").textContent = "Запрос…";
    const r = await call("GET", path);
    const head = `GET ${path} → ${r.status || "нет ответа"} · ${r.ms} мс\n\n`;
    if (!r.data) { $("eventsOut").textContent = head + (r.error || "Нет ответа"); banner(r.error); return; }
    const data = r.data.response ?? r.data;
    const count = Array.isArray(data) ? `Найдено событий: ${data.length}\n` : "";
    $("eventsOut").textContent = head + (r.data.message ? "Ошибка: " + r.data.message + "\n" : "") + count + pretty(data);
  }

  async function sendPartner(e) {
    e.preventDefault();
    let body;
    try { body = JSON.parse(e.target.body.value); }
    catch (err) { $("partnerOut").textContent = "Ошибка: тело запроса не является корректным JSON.\n" + err.message; return; }
    $("partnerOut").textContent = "Запрос…";
    const r = await call("POST", "/api/platform/partner/send", body, 30000);
    const head = `POST /api/platform/partner/send → ${r.status || "нет ответа"} · ${r.ms} мс\n\n`;
    if (!r.data) { $("partnerOut").textContent = head + (r.error || "Нет ответа"); return; }
    $("partnerOut").textContent = head + (r.data.message ? r.data.message + "\n\n" : "") + pretty(r.data.response ?? r.data);
  }

  // ---------- инициализация ----------
  const stamp = new Date().toISOString().replace(/\D/g, "").slice(0, 12);
  $("lgpFiles").value = `${stamp}00.lgp, ${stamp}01.lgp`;
  $("endpointForm").addEventListener("submit", (e) => {
    e.preventDefault();
    BASE = $("platformUrl").value.trim().replace(/\/+$/, "");
    safeSet("platformUrl", BASE);
    refreshStatus();
  });
  $("refreshStatus").addEventListener("click", refreshStatus);
  $("analyzeForm").addEventListener("submit", (e) => { e.preventDefault(); run(formData()); });
  $("badBtn").addEventListener("click", () => run({ ...formData(), lgpFiles: [] }));
  $("eventsForm").addEventListener("submit", getEvents);
  $("partnerForm").addEventListener("submit", sendPartner);
  refreshStatus();
})();
