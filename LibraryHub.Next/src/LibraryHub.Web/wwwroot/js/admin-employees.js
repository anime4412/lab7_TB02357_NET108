const employeeModal = document.querySelector("#employee-modal");
const employeeForm = document.querySelector("#employee-form");
const employeeModalError = document.querySelector("#employee-modal-error");
const employeeMessage = document.querySelector("#admin-message");

document.querySelectorAll(".admin-modal").forEach((dialog) => {
  dialog.querySelectorAll(".dialog-cancel").forEach((btn) => btn.addEventListener("click", () => dialog.close()));
  dialog.addEventListener("click", (ev) => { if (ev.target === dialog) dialog.close(); });
});

const openEmployee = (button = null) => {
  employeeForm.reset();
  if (employeeModalError) { employeeModalError.hidden = true; employeeModalError.textContent = ""; }
  employeeForm.elements.id.value = "";
  document.querySelector("#employee-form-title").textContent = button ? "Chỉnh sửa hồ sơ nhân viên" : "Thêm nhân viên mới";
  if (button) {
    for (const field of employeeForm.elements) {
      if (!field.name) continue;
      const key = field.name.replace(/[A-Z]/g, (x) => `-${x.toLowerCase()}`);
      field.value = button.dataset[field.name] ?? button.dataset[key] ?? "";
    }
  } else {
    const defaultSalary = employeeForm.elements.positionId?.selectedOptions[0]?.dataset.salary;
    if (defaultSalary) employeeForm.elements.salary.value = defaultSalary;
  }
  employeeModal?.showModal();
};

document.querySelector("#new-employee")?.addEventListener("click", () => openEmployee());
document.querySelectorAll(".edit-employee").forEach((button) => button.addEventListener("click", () => openEmployee(button)));

employeeForm?.elements.positionId?.addEventListener("change", (event) => {
  const salary = event.target.selectedOptions[0]?.dataset.salary;
  if (!employeeForm.elements.id.value && salary) employeeForm.elements.salary.value = salary;
});

employeeForm?.addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = employeeForm.querySelector("[type=submit]");
  if (!LibraryHub.setBusy(button, true)) return;
  const body = LibraryHub.formBody(employeeForm);
  const id = body.id;
  delete body.id;
  body.roleId = body.roleId === "" ? null : Number(body.roleId);
  body.statusOptionId = null;
  body.leaveStartedOn = body.leaveStartedOn || null;
  body.lastUnexcusedOn = null;
  try {
    await LibraryHub.request(id ? `/api/v1/employees/${id}` : "/api/v1/employees", {
      method: id ? "PUT" : "POST",
      body: JSON.stringify(body)
    });
    employeeModal?.close();
    LibraryHub.message(employeeMessage, "Đã lưu hồ sơ nhân viên.");
    setTimeout(() => location.reload(), 500);
  } catch (error) {
    if (employeeModalError) {
      employeeModalError.textContent = error.message;
      employeeModalError.hidden = false;
    } else {
      LibraryHub.message(employeeMessage, error.message, true);
    }
  } finally {
    LibraryHub.setBusy(button, false);
  }
});

document.querySelectorAll(".delete-employee").forEach((button) => button.addEventListener("click", async () => {
  const employeeName = button.dataset.name?.trim();
  if (!await LibraryHub.askConfirmation({
    title: "Xóa mềm hồ sơ nhân viên",
    message: employeeName
      ? `Hồ sơ “${employeeName}” sẽ ngừng xuất hiện trong danh sách nhân sự và khóa quyền truy cập liên kết.`
      : "Hồ sơ sẽ ngừng xuất hiện trong danh sách nhân sự.",
    confirmText: "Xóa hồ sơ",
    danger: true
  })) return;
  if (!LibraryHub.setBusy(button, true)) return;
  try {
    await LibraryHub.request(`/api/v1/employees/${button.dataset.id}`, { method: "DELETE" });
    button.closest("tr").remove();
    LibraryHub.message(employeeMessage, "Đã xóa mềm hồ sơ nhân viên.");
  } catch (error) {
    LibraryHub.setBusy(button, false);
    LibraryHub.message(employeeMessage, error.message, true);
  }
}));
