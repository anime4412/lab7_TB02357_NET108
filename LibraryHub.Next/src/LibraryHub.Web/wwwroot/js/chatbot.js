(() => {
  const root = document.querySelector("#lh-chatbot-root");
  if (!root) return;

  const fab = root.querySelector("#lh-chat-fab");
  const panel = root.querySelector("#lh-chat-panel");
  const closeBtn = root.querySelector("#lh-chat-close");
  const resetBtn = root.querySelector("#lh-chat-reset");
  const messagesEl = root.querySelector("#lh-chat-messages");
  const form = root.querySelector("#lh-chat-form");
  const input = root.querySelector("#lh-chat-input");
  const sendBtn = root.querySelector("#lh-chat-send");
  const startersEl = root.querySelector("#lh-chat-starters");
  const isReader = root.dataset.isReader === "true";

  const STORAGE_KEY = "lh_chatbot_history_v2";
  const ACTION_LABELS = {
    "/": "Trang chủ",
    "/#catalog": "Kho sách",
    "/me/cart": "Giỏ mượn sách",
    "/me/borrows": "Phiếu mượn của tôi",
    "/me/reservations": "Đặt trước",
    "/me/fines": "Khoản phạt",
    "/me/profile": "Hồ sơ cá nhân",
    "/support": "Trung tâm hỗ trợ",
    "/help": "Hướng dẫn",
    "/login": "Đăng nhập ngay"
  };

  let state = loadState();
  let busy = false;

  function loadState() {
    try {
      const raw = sessionStorage.getItem(STORAGE_KEY);
      if (raw) {
        const parsed = JSON.parse(raw);
        if (Array.isArray(parsed.messages)) {
          return {
            open: Boolean(parsed.open),
            supportMode: Boolean(parsed.supportMode),
            messages: parsed.messages.slice(-18)
          };
        }
      }
    } catch {}
    return {
      open: false,
      supportMode: false,
      messages: [
        {
          role: "model",
          text: "Xin chào! Mình là Trợ lý Thư viện AI. Bạn có thể hỏi gợi ý sách, quy định mượn trả hoặc bấm **Yêu cầu hỗ trợ** để gửi trực tiếp tới nhân viên thư viện.",
          books: [],
          actions: ["/#catalog", "/help"],
          ai: true
        }
      ]
    };
  }

  function saveState() {
    try {
      sessionStorage.setItem(STORAGE_KEY, JSON.stringify({
        open: state.open,
        supportMode: state.supportMode,
        messages: state.messages.slice(-18)
      }));
    } catch {}
  }

  function escapeHtml(text) {
    return String(text ?? "")
      .replaceAll("&", "&amp;")
      .replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;")
      .replaceAll('"', "&quot;")
      .replaceAll("'", "&#39;");
  }

  function formatReplyText(text) {
    return escapeHtml(text)
      .replace(/\[([^\]]+)\]\((\/[a-zA-Z0-9\-_/#?=&]*)\)/g, '<a href="$2" style="color:inherit;font-weight:600;text-decoration:underline">$1</a>')
      .replace(/\*\*(.+?)\*\*/g, "<strong>$1</strong>")
      .replace(/\n/g, "<br>");
  }

  function actionLabel(url) {
    if (ACTION_LABELS[url]) return ACTION_LABELS[url];
    if (url.startsWith("/support?ticketId=")) return "Xem phiếu hỗ trợ";
    return url;
  }

  function render() {
    panel.hidden = !state.open;
    fab.setAttribute("aria-expanded", String(state.open));
    root.classList.toggle("is-open", state.open);
    if (input) {
      input.placeholder = state.supportMode
        ? "Nhập nội dung yêu cầu hỗ trợ để gửi nhân viên (gõ 'hủy' để thoát)…"
        : "Hỏi về sách, mượn trả, gia hạn…";
    }

    messagesEl.innerHTML = state.messages.map((msg) => {
      const isUser = msg.role === "user";
      const booksHtml = Array.isArray(msg.books) && msg.books.length > 0
        ? `<div class="lh-chat-books">${msg.books.map((b) => `
            <a class="lh-chat-book" href="/books/${Number(b.id)}">
              ${b.coverImagePath ? `<img src="${escapeHtml(b.coverImagePath)}" alt="" loading="lazy" />` : `<span class="lh-chat-book-ph" aria-hidden="true">S</span>`}
              <span class="lh-chat-book-meta">
                <strong>${escapeHtml(b.title)}</strong>
                <span>${escapeHtml(b.author)} · Còn ${Number(b.availableQuantity)} cuốn</span>
              </span>
            </a>`).join("")}</div>`
        : "";
      const actionsHtml = !isUser && Array.isArray(msg.actions) && msg.actions.length > 0
        ? `<div class="lh-chat-actions">${msg.actions.map((url) => `
            <a class="lh-chat-action" href="${escapeHtml(url)}">${escapeHtml(actionLabel(url))}</a>`).join("")}</div>`
        : "";
      return `
        <div class="lh-chat-msg ${isUser ? "is-user" : "is-bot"}">
          <div class="lh-chat-bubble">${formatReplyText(msg.text)}</div>
          ${booksHtml}
          ${actionsHtml}
        </div>`;
    }).join("");

    if (busy) {
      messagesEl.insertAdjacentHTML("beforeend", `
        <div class="lh-chat-msg is-bot">
          <div class="lh-chat-bubble is-typing" aria-label="Đang trả lời"><span></span><span></span><span></span></div>
        </div>`);
    }

    if (startersEl) {
      startersEl.querySelectorAll("[data-chat-prompt]").forEach((btn) => {
        btn.hidden = state.messages.length > 2;
      });
      const supportChip = startersEl.querySelector("[data-chat-support]");
      if (supportChip) {
        supportChip.classList.toggle("is-active", state.supportMode);
        supportChip.textContent = state.supportMode ? "Đang gửi hỗ trợ (bấm để hủy)" : "Yêu cầu hỗ trợ";
      }
    }
    messagesEl.scrollTop = messagesEl.scrollHeight;
  }

  function startSupportFlow() {
    state.open = true;
    if (state.supportMode) {
      state.supportMode = false;
      state.messages.push({
        role: "model",
        text: "Đã hủy chế độ gửi yêu cầu hỗ trợ. Bạn có thể tiếp tục hỏi trợ lý AI bất kỳ câu hỏi nào.",
        books: [],
        actions: []
      });
      saveState();
      render();
      input?.focus();
      return;
    }

    state.messages.push({ role: "user", text: "Yêu cầu hỗ trợ" });
    if (!isReader) {
      state.messages.push({
        role: "model",
        text: "Để gửi yêu cầu hỗ trợ trực tiếp về cho nhân viên thư viện, vui lòng đăng nhập bằng tài khoản **Độc giả** trước nhé.",
        books: [],
        actions: ["/login"]
      });
    } else {
      state.supportMode = true;
      state.messages.push({
        role: "model",
        text: "**Yêu cầu hỗ trợ của bạn là gì?**\nHãy nhập chi tiết vấn đề bạn cần thư viện hỗ trợ (VD: mượn trả, gia hạn, tiền phạt, tìm sách…), mình sẽ gửi thông báo trực tiếp tới nhân viên ngay.",
        books: [],
        actions: []
      });
    }
    saveState();
    render();
    input?.focus();
  }

  async function submitSupportRequest(clean) {
    if (clean.toLowerCase() === "hủy" || clean.toLowerCase() === "huy") {
      state.supportMode = false;
      state.messages.push({ role: "user", text: clean });
      state.messages.push({ role: "model", text: "Đã hủy gửi yêu cầu hỗ trợ.", books: [], actions: [] });
      saveState();
      render();
      return;
    }

    state.messages.push({ role: "user", text: clean });
    state.open = true;
    busy = true;
    input.value = "";
    sendBtn.disabled = true;
    saveState();
    render();

    const shortSubject = clean.length > 72 ? `Hỗ trợ: ${clean.slice(0, 72)}…` : `Hỗ trợ: ${clean}`;
    try {
      const resp = await fetch("/api/v1/support/tickets", {
        method: "POST",
        credentials: "same-origin",
        headers: {
          "Content-Type": "application/json",
          "X-LibraryHub-Request": "XMLHttpRequest"
        },
        body: JSON.stringify({ subject: shortSubject, message: clean })
      });
      if (!resp.ok) {
        const err = await resp.json().catch(() => ({}));
        throw new Error(err.detail || err.title || `HTTP ${resp.status}`);
      }
      const ticket = await resp.json();
      state.supportMode = false;
      state.messages.push({
        role: "model",
        text: `Đã gửi yêu cầu hỗ trợ thành công (**Mã: ${ticket.code}**)!\nNhân viên thư viện đã nhận được thông báo về nội dung của bạn và sẽ phản hồi sớm nhất.`,
        books: [],
        actions: [`/support?ticketId=${ticket.id}`, "/support"]
      });
    } catch (error) {
      state.messages.push({
        role: "model",
        text: `Không thể gửi yêu cầu hỗ trợ lúc này (${error.message}). Bạn có thể thử lại hoặc mở trang Trung tâm hỗ trợ.`,
        books: [],
        actions: ["/support"]
      });
    } finally {
      busy = false;
      sendBtn.disabled = false;
      saveState();
      render();
      input?.focus();
    }
  }

  async function ask(questionText) {
    const clean = String(questionText || "").trim();
    if (!clean || busy) return;

    if (state.supportMode) {
      await submitSupportRequest(clean);
      return;
    }

    const lower = clean.toLowerCase();
    if (lower === "yêu cầu hỗ trợ" || lower === "yeu cau ho tro" || lower === "cần hỗ trợ nhân viên") {
      startSupportFlow();
      return;
    }

    const history = state.messages
      .filter((m) => m.role === "user" || m.role === "model")
      .slice(-6)
      .map((m) => ({ role: m.role, text: m.text }));

    state.messages.push({ role: "user", text: clean });
    state.open = true;
    busy = true;
    input.value = "";
    sendBtn.disabled = true;
    saveState();
    render();

    try {
      const resp = await fetch("/api/v1/help/chat", {
        method: "POST",
        credentials: "same-origin",
        headers: {
          "Content-Type": "application/json",
          "X-LibraryHub-Request": "XMLHttpRequest"
        },
        body: JSON.stringify({ question: clean, history })
      });
      if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
      const data = await resp.json();
      state.messages.push({
        role: "model",
        text: data.answer || "Mình chưa có phản hồi cho câu hỏi này.",
        books: Array.isArray(data.books) ? data.books : [],
        actions: Array.isArray(data.suggestedActions) ? data.suggestedActions : [],
        ai: Boolean(data.poweredByAi)
      });
    } catch {
      state.messages.push({
        role: "model",
        text: "Kết nối trợ lý AI tạm gián đoạn. Bạn có thể bấm **Yêu cầu hỗ trợ** để gửi thẳng về cho nhân viên thư viện.",
        books: [],
        actions: ["/support", "/help"],
        ai: false
      });
    } finally {
      busy = false;
      sendBtn.disabled = false;
      saveState();
      render();
      input.focus();
    }
  }

  fab?.addEventListener("click", () => {
    state.open = !state.open;
    saveState();
    render();
    if (state.open) input?.focus();
  });

  closeBtn?.addEventListener("click", () => {
    state.open = false;
    saveState();
    render();
  });

  resetBtn?.addEventListener("click", () => {
    sessionStorage.removeItem(STORAGE_KEY);
    state = loadState();
    state.open = true;
    saveState();
    render();
    input?.focus();
  });

  startersEl?.querySelector("[data-chat-support]")?.addEventListener("click", startSupportFlow);
  startersEl?.querySelectorAll("[data-chat-prompt]").forEach((btn) => {
    btn.addEventListener("click", () => ask(btn.dataset.chatPrompt || btn.textContent || ""));
  });

  form?.addEventListener("submit", (e) => {
    e.preventDefault();
    ask(input?.value || "");
  });

  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && state.open) {
      state.open = false;
      saveState();
      render();
    }
  });

  render();
})();
