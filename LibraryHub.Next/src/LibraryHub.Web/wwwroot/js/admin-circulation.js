const circulationMessage = document.querySelector("#admin-message");
const walkinModal = document.querySelector("#walkin-modal");
const walkinForm = document.querySelector("#walkin-form");
const walkinError = document.querySelector("#walkin-modal-error");

document.querySelectorAll(".admin-modal").forEach((dialog) => {
  dialog.querySelectorAll(".dialog-cancel").forEach((btn) => btn.addEventListener("click", () => dialog.close()));
  dialog.addEventListener("click", (ev) => { if (ev.target === dialog) dialog.close(); });
});

document.querySelector("#toggle-walkin-btn")?.addEventListener("click", () => {
  if (!walkinModal) return;
  if (walkinError) { walkinError.hidden = true; walkinError.textContent = ""; }
  walkinModal.showModal();
});

walkinForm?.addEventListener("submit", async (event) => {
  event.preventDefault();
  const submit = walkinForm.querySelector("[type=submit]");
  if (!LibraryHub.setBusy(submit, true)) return;
  try {
    walkinForm.dataset.idempotencyKey ||= crypto.randomUUID();
    const payload = {
      readerId: Number(walkinForm.elements.readerId.value),
      lines: [{ bookId: Number(walkinForm.elements.bookId.value), quantity: Number(walkinForm.elements.quantity.value) }],
      note: walkinForm.elements.note.value || null,
      deliverImmediately: walkinForm.elements.deliverImmediately.checked
    };
    const res = await LibraryHub.request("/api/v1/borrows/walk-in", {
      method: "POST",
      headers: { "Idempotency-Key": walkinForm.dataset.idempotencyKey },
      body: JSON.stringify(payload)
    });
    delete walkinForm.dataset.idempotencyKey;
    walkinModal?.close();
    LibraryHub.message(circulationMessage, `Đã lập phiếu ${res.code} tại quầy.`);
    setTimeout(() => location.reload(), 650);
  } catch (error) {
    if (walkinError) {
      walkinError.textContent = error.message;
      walkinError.hidden = false;
    } else {
      LibraryHub.message(circulationMessage, error.message, true);
    }
  } finally {
    LibraryHub.setBusy(submit, false);
  }
});

document.querySelectorAll(".circulation-action").forEach((button) => button.addEventListener("click", async () => {
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    await LibraryHub.request(button.dataset.endpoint, { method: "POST", body: button.dataset.body || undefined });
    LibraryHub.message(circulationMessage, "Đã cập nhật trạng thái phiếu.");
    setTimeout(() => location.reload(), 500);
  } catch (error) { LibraryHub.message(circulationMessage, error.message, true); }
  finally { LibraryHub.setBusy(button, false); }
}));

const syncReturnLineState = (line) => {
  const condition = Number(line.querySelector(".return-condition")?.value);
  const damageInput = line.querySelector(".return-damage");
  const hint = line.querySelector(".return-hint");
  if (!damageInput) return;
  if (condition === 1) {
    damageInput.disabled = false;
    damageInput.min = "1";
    if (!Number(damageInput.value)) damageInput.value = "25";
    if (hint) hint.textContent = "Hư hỏng: tính % giá sách, sách không tự hoàn vào kho khả dụng.";
  } else if (condition === 2) {
    damageInput.value = "0";
    damageInput.min = "0";
    damageInput.disabled = true;
    if (hint) hint.textContent = "Mất sách: phạt 100% giá sách và trừ khỏi tổng kho.";
  } else {
    damageInput.value = "0";
    damageInput.min = "0";
    damageInput.disabled = true;
    if (hint) hint.textContent = "Nguyên vẹn: hoàn kho khả dụng, chỉ tính trễ hạn nếu có.";
  }
};

document.querySelectorAll(".return-line").forEach((line) => {
  syncReturnLineState(line);
  line.querySelector(".return-condition")?.addEventListener("change", () => syncReturnLineState(line));
});

document.querySelectorAll(".open-return").forEach((button) => button.addEventListener("click", () => {
  const modal = document.getElementById(button.dataset.modalId || "");
  if (!modal) return;
  const err = modal.querySelector(".return-modal-error");
  if (err) { err.hidden = true; err.textContent = ""; }
  modal.querySelectorAll(".return-line").forEach(syncReturnLineState);
  modal.showModal();
}));

document.querySelectorAll(".cancel-return").forEach((button) => button.addEventListener("click", () => {
  button.closest("dialog")?.close();
}));

document.querySelectorAll(".return-form").forEach((form) => form.addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = form.querySelector("[type=submit]");
  const errBox = form.querySelector(".return-modal-error");
  if (!LibraryHub.setBusy(button, true)) return;
  const lines = [...form.querySelectorAll(".return-line")].map((line) => {
    const condition = Number(line.querySelector(".return-condition").value);
    const damagePercent = condition === 1 ? Number(line.querySelector(".return-damage").value) : 0;
    return {
      borrowDetailId: Number(line.dataset.detailId),
      quantity: Number(line.querySelector(".return-quantity").value),
      condition,
      damagePercent,
      note: line.querySelector(".return-note").value || null
    };
  });
  try {
    form.dataset.idempotencyKey ||= crypto.randomUUID();
    const result = await LibraryHub.request(form.dataset.endpoint, {
      method: "POST",
      headers: { "Idempotency-Key": form.dataset.idempotencyKey },
      body: JSON.stringify({ lines })
    });
    delete form.dataset.idempotencyKey;
    form.closest("dialog")?.close();
    LibraryHub.message(circulationMessage, result.fineId
      ? `Đã trả sách, phát sinh phạt ${Number(result.fineAmount).toLocaleString("vi-VN")}đ.`
      : "Đã ghi nhận trả sách, không phát sinh phạt.");
    setTimeout(() => location.reload(), 700);
  } catch (error) {
    if (errBox) {
      errBox.textContent = error.message;
      errBox.hidden = false;
    } else {
      LibraryHub.message(circulationMessage, error.message, true);
    }
  } finally {
    LibraryHub.setBusy(button, false);
  }
}));

document.querySelectorAll(".fine-collect").forEach((button) => button.addEventListener("click", async () => {
  const remaining = Number(button.dataset.remaining || 0);
  const code = button.dataset.code || "";
  if (!await LibraryHub.askConfirmation({
    title: "Xác nhận thu phạt tại quầy",
    message: `Ghi nhận độc giả đã thanh toán đủ ${remaining.toLocaleString("vi-VN")}đ cho khoản phạt ${code}?`,
    confirmText: "Đã thu đủ"
  })) return;
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    await LibraryHub.request(`/api/v1/fines/${button.dataset.id}/collect`, {
      method: "POST",
      body: JSON.stringify({ amount: remaining })
    });
    LibraryHub.message(circulationMessage, `Đã xác nhận thu đủ khoản phạt ${code}.`);
    setTimeout(() => location.reload(), 550);
  } catch (error) {
    LibraryHub.setBusy(button, false);
    LibraryHub.message(circulationMessage, error.message, true);
  }
}));

document.querySelectorAll(".fine-waive").forEach((button) => button.addEventListener("click", async () => {
  const code = button.dataset.code || "";
  if (!await LibraryHub.askConfirmation({
    title: "Miễn giảm khoản phạt",
    message: `Xác nhận miễn toàn bộ dư nợ cho khoản phạt ${code}? Thao tác sẽ thông báo tới độc giả.`,
    confirmText: "Miễn phạt",
    danger: true
  })) return;
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    await LibraryHub.request(`/api/v1/fines/${button.dataset.id}/waive`, {
      method: "POST",
      body: JSON.stringify({ reason: "Thủ thư xác nhận miễn tại quầy" })
    });
    LibraryHub.message(circulationMessage, `Đã miễn khoản phạt ${code}.`);
    setTimeout(() => location.reload(), 550);
  } catch (error) {
    LibraryHub.setBusy(button, false);
    LibraryHub.message(circulationMessage, error.message, true);
  }
}));

document.querySelectorAll(".fine-approve-transfer").forEach((button) => button.addEventListener("click", async () => {
  const code = button.dataset.code || "";
  const amount = Number(button.dataset.amount || 0);
  const tx = button.dataset.tx || "";
  if (!await LibraryHub.askConfirmation({
    title: "Xác nhận chuyển khoản VietQR",
    message: `Xác nhận đã nhận đủ ${amount.toLocaleString("vi-VN")}đ (Mã GD: ${tx}) cho khoản phạt ${code}?`,
    confirmText: "Đã nhận tiền"
  })) return;
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    await LibraryHub.request(`/api/v1/fines/${button.dataset.id}/approve-transfer`, { method: "POST" });
    LibraryHub.message(circulationMessage, `Đã xác nhận thanh toán VietQR cho khoản phạt ${code}.`);
    setTimeout(() => location.reload(), 550);
  } catch (error) {
    LibraryHub.setBusy(button, false);
    LibraryHub.message(circulationMessage, error.message, true);
  }
}));

document.querySelectorAll(".fine-reject-transfer").forEach((button) => button.addEventListener("click", async () => {
  const code = button.dataset.code || "";
  if (!await LibraryHub.askConfirmation({
    title: "Từ chối xác nhận chuyển khoản",
    message: `Từ chối giao dịch VietQR cho khoản phạt ${code} và thông báo cho độc giả kiểm tra lại?`,
    confirmText: "Từ chối chuyển khoản",
    danger: true
  })) return;
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    await LibraryHub.request(`/api/v1/fines/${button.dataset.id}/reject-transfer`, {
      method: "POST",
      body: JSON.stringify({ reason: "Chưa tìm thấy giao dịch khớp trên sao kê thư viện." })
    });
    LibraryHub.message(circulationMessage, `Đã từ chối xác nhận chuyển khoản cho khoản phạt ${code}.`);
    setTimeout(() => location.reload(), 550);
  } catch (error) {
    LibraryHub.setBusy(button, false);
    LibraryHub.message(circulationMessage, error.message, true);
  }
}));

document.querySelectorAll(".reservation-status").forEach((select) => {
  select.value = select.dataset.current;
  select.addEventListener("change", async () => {
    select.disabled = true;
    try {
      await LibraryHub.request(`/api/v1/reservations/${select.dataset.id}/status`, {
        method: "PATCH", body: JSON.stringify({ status: Number(select.value) })
      });
      select.dataset.current = select.value;
      LibraryHub.message(circulationMessage, "Đã cập nhật đặt trước.");
      setTimeout(() => location.reload(), 500);
    } catch (error) {
      select.value = select.dataset.current;
      LibraryHub.message(circulationMessage, error.message, true);
    } finally {
      select.disabled = false;
    }
  });
});

// Universal Counter QR / Barcode Scanner (Modal + Camera via jsQR + Image Upload + USB/Manual)
(() => {
  const modal = document.querySelector("#scanner-modal");
  const toggleBtn = document.querySelector("#toggle-scanner-btn");
  const closeBtn = document.querySelector("#close-scanner-btn");
  const form = document.querySelector("#scanner-lookup-form");
  const input = document.querySelector("#scanner-code-input");
  const resultHost = document.querySelector("#scanner-result");
  const startCamBtn = document.querySelector("#start-camera-scan");
  const stopCamBtn = document.querySelector("#stop-camera-scan");
  const fileInput = document.querySelector("#scanner-file-input");
  const videoWrap = document.querySelector("#scanner-video-wrap");
  const video = document.querySelector("#scanner-video");
  const canvas = document.querySelector("#scanner-canvas");
  const camStatus = document.querySelector("#scanner-camera-status");
  if (!modal || !form || !input || !resultHost) return;

  let mediaStream = null;
  let rafId = null;
  let scanning = false;

  const stopCamera = () => {
    scanning = false;
    if (rafId) { cancelAnimationFrame(rafId); rafId = null; }
    if (mediaStream) { mediaStream.getTracks().forEach((t) => t.stop()); mediaStream = null; }
    if (video) video.srcObject = null;
    if (videoWrap) videoWrap.hidden = true;
    if (startCamBtn) startCamBtn.hidden = false;
    if (stopCamBtn) stopCamBtn.hidden = true;
  };

  toggleBtn?.addEventListener("click", () => {
    modal.showModal();
    requestAnimationFrame(() => input.focus());
  });
  closeBtn?.addEventListener("click", () => { stopCamera(); modal.close(); });
  modal.addEventListener("close", stopCamera);

  async function lookupCode(code) {
    const trimmed = (code || "").trim();
    if (!trimmed) return;
    resultHost.innerHTML = `<p class="empty-inline">Đang tra cứu mã <code>${trimmed}</code>…</p>`;
    try {
      const data = await LibraryHub.request(`/api/v1/circulation/lookup?code=${encodeURIComponent(trimmed)}`);
      if (data.kind === "slip") {
        resultHost.innerHTML = `
          <div class="scanner-match-card">
            <span class="eyebrow">Phiếu mượn khớp mã</span>
            <h3>${data.code}</h3>
            <p>Độc giả: <strong>${data.readerName || "-"}</strong> (${data.readerCode || ""}) · ${data.totalBooks} cuốn · <strong>${data.status}</strong></p>
            <div class="action-row">
              <a class="button button-small" href="${data.redirectUrl}">Mở phiếu để xử lý</a>
              <a class="button button-small button-secondary" href="/admin/circulation/print/${data.id}" target="_blank" rel="noopener">In phiếu</a>
            </div>
          </div>`;
      } else if (data.kind === "reader") {
        resultHost.innerHTML = `
          <div class="scanner-match-card">
            <span class="eyebrow">Thẻ độc giả hợp lệ</span>
            <h3>${data.fullName} (${data.code})</h3>
            <p>Hạn thẻ: <strong>${data.expiresOn}</strong> · Đang mượn: <strong>${data.activeBorrows}</strong> phiếu · Phạt chưa nộp: <strong>${Number(data.unpaidFines || 0).toLocaleString("vi-VN")}đ</strong></p>
            <div class="action-row">
              <button class="button button-small" type="button" id="scanner-open-walkin-reader">Lập phiếu tại quầy cho độc giả này</button>
              <a class="button button-small button-secondary" href="${data.filterUrl}">Xem phiếu của độc giả</a>
            </div>
          </div>`;
        resultHost.querySelector("#scanner-open-walkin-reader")?.addEventListener("click", () => {
          stopCamera();
          modal.close();
          if (walkinModal && walkinForm) {
            walkinForm.elements.readerId.value = String(data.id);
            walkinModal.showModal();
          }
        });
      } else if (data.kind === "book") {
        resultHost.innerHTML = `
          <div class="scanner-match-card">
            <span class="eyebrow">Đầu sách trong kho</span>
            <h3>${data.title}</h3>
            <p>ISBN: <code>${data.isbn}</code> · Tác giả: ${data.author || "-"} · Khả dụng: <strong>${data.availableQuantity}/${data.totalQuantity}</strong> (${data.status})</p>
            <div class="action-row">
              <button class="button button-small" type="button" id="scanner-open-walkin-book" ${data.availableQuantity > 0 ? "" : "disabled"}>Chọn vào phiếu tại quầy</button>
              <a class="button button-small button-secondary" href="${data.detailUrl}" target="_blank" rel="noopener">Xem chi tiết sách</a>
            </div>
          </div>`;
        resultHost.querySelector("#scanner-open-walkin-book")?.addEventListener("click", () => {
          stopCamera();
          modal.close();
          if (walkinModal && walkinForm) {
            walkinForm.elements.bookId.value = String(data.id);
            walkinModal.showModal();
          }
        });
      }
    } catch (error) {
      resultHost.innerHTML = `<div class="alert alert-error">${error.message}</div>`;
    }
  }

  form.addEventListener("submit", (event) => {
    event.preventDefault();
    lookupCode(input.value);
  });

  function decodeCanvasWithJsQr(ctx, width, height) {
    if (typeof window.jsQR !== "function" || width <= 0 || height <= 0) return null;
    const imgData = ctx.getImageData(0, 0, width, height);
    const decoded = window.jsQR(imgData.data, width, height, { inversionAttempts: "attemptBoth" });
    return decoded?.data || null;
  }

  startCamBtn?.addEventListener("click", async () => {
    if (!navigator.mediaDevices || typeof navigator.mediaDevices.getUserMedia !== "function") {
      if (camStatus) camStatus.textContent = "Trình duyệt hoặc địa chỉ hiện tại chưa cấp quyền Camera (cần HTTPS hoặc localhost). Bạn có thể dùng nút 'Chọn ảnh mã QR' hoặc nhập mã trực tiếp.";
      return;
    }
    if (camStatus) camStatus.textContent = "Đang xin quyền truy cập camera…";
    try {
      try {
        mediaStream = await navigator.mediaDevices.getUserMedia({
          video: { facingMode: { ideal: "environment" }, width: { ideal: 1280 }, height: { ideal: 720 } },
          audio: false
        });
      } catch {
        mediaStream = await navigator.mediaDevices.getUserMedia({ video: true, audio: false });
      }

      video.srcObject = mediaStream;
      if (videoWrap) videoWrap.hidden = false;
      await video.play();
      startCamBtn.hidden = true;
      stopCamBtn.hidden = false;
      scanning = true;
      if (camStatus) camStatus.textContent = "Camera đã bật — đưa mã QR vào khung hình để tự động nhận diện…";

      const ctx = canvas.getContext("2d", { willReadFrequently: true });
      const nativeDetector = ("BarcodeDetector" in window)
        ? new window.BarcodeDetector({ formats: ["qr_code", "ean_13", "code_128"] })
        : null;

      let lastTick = 0;
      const tick = async (ts) => {
        if (!scanning) return;
        if (ts - lastTick >= 180 && video.readyState >= 2 && video.videoWidth > 0) {
          lastTick = ts;
          canvas.width = video.videoWidth;
          canvas.height = video.videoHeight;
          ctx.drawImage(video, 0, 0, canvas.width, canvas.height);

          let found = decodeCanvasWithJsQr(ctx, canvas.width, canvas.height);
          if (!found && nativeDetector) {
            try {
              const detected = await nativeDetector.detect(canvas);
              if (detected.length > 0 && detected[0].rawValue) found = detected[0].rawValue;
            } catch { /* ignore */ }
          }
          if (found) {
            input.value = found;
            stopCamera();
            if (camStatus) camStatus.textContent = `Đã quét thành công mã: ${found}`;
            lookupCode(found);
            return;
          }
        }
        rafId = requestAnimationFrame(tick);
      };
      rafId = requestAnimationFrame(tick);
    } catch (err) {
      const msg = err?.name === "NotAllowedError"
        ? "Bạn đã từ chối quyền Camera. Hãy bấm biểu tượng ổ khóa trên thanh địa chỉ để cho phép Camera, hoặc dùng nút 'Chọn ảnh mã QR'."
        : err?.name === "NotFoundError"
          ? "Không tìm thấy thiết bị Camera trên máy này. Bạn có thể dùng nút 'Chọn ảnh mã QR' hoặc máy quét USB."
          : `Không thể bật camera (${err?.message || "lỗi thiết bị"}). Hãy thử tải ảnh mã QR lên.`;
      if (camStatus) camStatus.textContent = msg;
      stopCamera();
    }
  });

  stopCamBtn?.addEventListener("click", () => {
    stopCamera();
    if (camStatus) camStatus.textContent = "Đã tắt camera.";
  });

  fileInput?.addEventListener("change", async () => {
    const file = fileInput.files?.[0];
    if (!file) return;
    if (camStatus) camStatus.textContent = "Đang đọc mã QR từ hình ảnh…";
    const url = URL.createObjectURL(file);
    try {
      const img = new Image();
      await new Promise((resolve, reject) => {
        img.onload = resolve;
        img.onerror = reject;
        img.src = url;
      });
      const w = Math.max(256, img.naturalWidth || 512);
      const h = Math.max(256, img.naturalHeight || 512);
      canvas.width = w;
      canvas.height = h;
      const ctx = canvas.getContext("2d", { willReadFrequently: true });
      ctx.fillStyle = "#ffffff";
      ctx.fillRect(0, 0, w, h);
      ctx.drawImage(img, 0, 0, w, h);
      const decoded = decodeCanvasWithJsQr(ctx, w, h);
      if (decoded) {
        input.value = decoded;
        if (camStatus) camStatus.textContent = `Đã giải mã từ ảnh: ${decoded}`;
        lookupCode(decoded);
      } else {
        if (camStatus) camStatus.textContent = "Không nhận diện được mã QR trong ảnh này. Hãy chọn ảnh rõ nét hơn.";
      }
    } catch {
      if (camStatus) camStatus.textContent = "Không thể đọc tệp ảnh đã chọn.";
    } finally {
      URL.revokeObjectURL(url);
      fileInput.value = "";
    }
  });
})();
