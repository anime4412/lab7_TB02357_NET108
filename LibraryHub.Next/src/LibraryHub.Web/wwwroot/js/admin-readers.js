const readerModal = document.querySelector("#reader-modal");
const readerForm = document.querySelector("#reader-form");
const readerModalError = document.querySelector("#reader-modal-error");
const lockModal = document.querySelector("#lock-reader-modal");
const lockForm = document.querySelector("#lock-reader-form");
const readerMessage = document.querySelector("#admin-message");

document.querySelectorAll(".admin-modal").forEach((dialog) => {
  dialog.querySelectorAll(".dialog-cancel").forEach((btn) => btn.addEventListener("click", () => dialog.close()));
  dialog.addEventListener("click", (ev) => { if (ev.target === dialog) dialog.close(); });
});

document.querySelectorAll(".edit-reader").forEach((button) => button.addEventListener("click", () => {
  if (readerModalError) { readerModalError.hidden = true; readerModalError.textContent = ""; }
  for (const field of readerForm.elements) {
    if (!field.name) continue;
    const key = field.name.replace(/[A-Z]/g, (x) => `-${x.toLowerCase()}`);
    field.value = button.dataset[field.name] ?? button.dataset[key] ?? "";
  }
  readerForm.elements.isVerified.checked = button.dataset.isVerified === "true";
  readerModal?.showModal();
}));

readerForm?.addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = readerForm.querySelector("[type=submit]");
  if (!LibraryHub.setBusy(button, true)) return;
  const values = LibraryHub.formBody(readerForm);
  const id = values.id;
  const operational = {
    fullName: values.fullName,
    dateOfBirth: values.dateOfBirth || null,
    phone: values.phone || null,
    address: values.address || null,
    identityNumber: values.identityNumber || null,
    expiresOn: values.expiresOn,
    maxBorrowBooks: values.maxBorrowBooks,
    type: values.type,
    gender: values.gender,
    isVerified: readerForm.elements.isVerified.checked,
    commentLockMode: values.commentLockMode,
    commentBlockedUntil: values.commentBlockedUntil || null,
    bio: values.bio || null,
    activeBadge: values.activeBadge || null,
    avatarPath: values.avatarPath || null,
    coverImagePath: values.coverImagePath || null,
    backgroundPath: values.backgroundPath || null
  };
  try {
    await LibraryHub.request(`/api/v1/readers/${id}`, { method: "PUT", body: JSON.stringify(operational) });
    readerModal?.close();
    LibraryHub.message(readerMessage, "Đã cập nhật hồ sơ độc giả.");
    setTimeout(() => location.reload(), 550);
  } catch (error) {
    if (readerModalError) {
      readerModalError.textContent = error.message;
      readerModalError.hidden = false;
    } else {
      LibraryHub.message(readerMessage, error.message, true);
    }
  } finally {
    LibraryHub.setBusy(button, false);
  }
});

document.querySelectorAll(".lock-reader").forEach((button) => button.addEventListener("click", () => {
  if (!lockForm || !lockModal) return;
  lockForm.reset();
  lockForm.elements.id.value = button.dataset.id || "";
  const desc = document.querySelector("#lock-reader-desc");
  if (desc) desc.textContent = `Tài khoản của độc giả ${button.dataset.name || ""} sẽ bị khóa ngay lập tức và không thể đăng nhập cho đến khi được mở lại.`;
  lockModal.showModal();
}));

lockForm?.addEventListener("submit", async (event) => {
  event.preventDefault();
  const btn = lockForm.querySelector("[type=submit]");
  if (!LibraryHub.setBusy(btn, true)) return;
  try {
    const id = lockForm.elements.id.value;
    const reason = lockForm.elements.reason.value.trim();
    await LibraryHub.request(`/api/v1/readers/${id}/lock`, {
      method: "POST",
      body: JSON.stringify({ reason })
    });
    lockModal?.close();
    LibraryHub.message(readerMessage, "Đã khóa tài khoản độc giả.");
    setTimeout(() => location.reload(), 550);
  } catch (error) {
    LibraryHub.message(readerMessage, error.message, true);
  } finally {
    LibraryHub.setBusy(btn, false);
  }
});

document.querySelectorAll(".unlock-reader").forEach((button) => button.addEventListener("click", async () => {
  if (!await LibraryHub.askConfirmation({
    title: "Mở khóa tài khoản độc giả",
    message: `Cho phép độc giả ${button.dataset.name || ""} đăng nhập và sử dụng thư viện trở lại?`,
    confirmText: "Mở khóa tài khoản"
  })) return;
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    await LibraryHub.request(`/api/v1/readers/${button.dataset.id}/unlock`, { method: "POST" });
    LibraryHub.message(readerMessage, "Đã mở khóa tài khoản độc giả.");
    setTimeout(() => location.reload(), 550);
  } catch (error) {
    LibraryHub.setBusy(button, false);
    LibraryHub.message(readerMessage, error.message, true);
  }
}));
