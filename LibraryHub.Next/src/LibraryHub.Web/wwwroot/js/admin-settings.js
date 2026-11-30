const settingsMessage = document.querySelector("#admin-message");

document.querySelector("#settings-form")?.addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const button = form.querySelector("[type=submit]");
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    const body = LibraryHub.formBody(form);
    body.enableAutoEmailReminders = Boolean(
      form.querySelector('input[name="enableAutoEmailReminders"]')?.checked
    );
    await LibraryHub.request("/api/v1/settings", {
      method: "PUT",
      body: JSON.stringify(body)
    });
    LibraryHub.message(settingsMessage, "Đã lưu cấu hình nghiệp vụ và lịch nhắc Email.");
  } catch (error) {
    LibraryHub.message(settingsMessage, error.message, true);
  } finally {
    LibraryHub.setBusy(button, false);
  }
});

document.querySelector("#sim-fine-picker")?.addEventListener("change", (event) => {
  const select = event.currentTarget;
  const option = select.selectedOptions?.[0];
  if (!option || !option.dataset.code) return;
  const amountInput = document.querySelector("#sim-amount");
  const contentInput = document.querySelector("#sim-content");
  if (amountInput && option.dataset.remaining) {
    amountInput.value = option.dataset.remaining;
  }
  if (contentInput) {
    contentInput.value = `THANHTOAN ${option.dataset.code}`;
  }
});

document.querySelector("#webhook-simulate-form")?.addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const button = form.querySelector("[type=submit]");
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    const body = LibraryHub.formBody(form);
    const result = await LibraryHub.request("/api/v1/admin/webhooks/simulate", {
      method: "POST",
      body: JSON.stringify(body)
    });
    const isMatch = result.status === "MatchedPaid" || result.status === "MatchedPartial";
    LibraryHub.message(
      settingsMessage,
      `[${result.statusLabel}] ${result.message}`,
      !isMatch && result.status === "Unmatched"
    );
    setTimeout(() => location.assign("/admin/settings#vietqr-webhook"), 850);
    setTimeout(() => location.reload(), 900);
  } catch (error) {
    LibraryHub.message(settingsMessage, error.message, true);
  } finally {
    LibraryHub.setBusy(button, false);
  }
});

document.querySelector("#run-reminders-btn")?.addEventListener("click", async (event) => {
  const button = event.currentTarget;
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    const summary = await LibraryHub.request("/api/v1/admin/reminders/run", {
      method: "POST"
    });
    const modeNote = summary.smtpConfigured
      ? "qua máy chủ SMTP"
      : "ở chế độ ghi nhật ký nội bộ (chưa cấu hình SMTP)";
    LibraryHub.message(
      settingsMessage,
      `Quét nhắc hạn hoàn tất ${modeNote}: ${summary.dueSoonSent} sắp đến hạn, ${summary.overdueSent} quá hạn, ${summary.skippedDisabledOrDuplicate} bỏ qua (đã nhắc trước đó hoặc tắt).`
    );
    setTimeout(() => {
      location.hash = "#email-reminders";
      location.reload();
    }, 900);
  } catch (error) {
    LibraryHub.message(settingsMessage, error.message, true);
  } finally {
    LibraryHub.setBusy(button, false);
  }
});

document.querySelector("#test-email-form")?.addEventListener("submit", async (event) => {
  event.preventDefault();
  const form = event.currentTarget;
  const button = form.querySelector("[type=submit]");
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    const body = LibraryHub.formBody(form);
    const result = await LibraryHub.request("/api/v1/admin/reminders/test-email", {
      method: "POST",
      body: JSON.stringify(body)
    });
    LibraryHub.message(
      settingsMessage,
      `Email thử nghiệm tới ${result.recipientEmail}: ${result.status}.`
    );
    setTimeout(() => {
      location.hash = "#email-reminders";
      location.reload();
    }, 850);
  } catch (error) {
    LibraryHub.message(settingsMessage, error.message, true);
  } finally {
    LibraryHub.setBusy(button, false);
  }
});

document.querySelectorAll(".copy-chip[data-copy]").forEach((btn) => {
  btn.addEventListener("click", async () => {
    const text = btn.dataset.copy || "";
    try {
      await navigator.clipboard.writeText(text);
      const prev = btn.textContent;
      btn.textContent = "Đã chép";
      setTimeout(() => { btn.textContent = prev; }, 1400);
    } catch {
      LibraryHub.message(settingsMessage, `Đường dẫn: ${text}`);
    }
  });
});
