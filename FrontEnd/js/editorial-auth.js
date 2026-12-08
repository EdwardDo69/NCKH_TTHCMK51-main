(() => {
  const $ = (id) => document.getElementById(id);
  const moveToWorkspace = (user) => {
    window.location.replace(user?.role === "Admin" ? "./admin/quan-tri-he-thong.html" : "./");
  };
  if (isAuthenticated() && getStoredUser()) {
    moveToWorkspace(getStoredUser());
    return;
  }

  const adminLogin = new URLSearchParams(location.search).has("quan-tri");
  const roleButtons = [...document.querySelectorAll("[data-role]")];
  const form = $("auth-form");
  const name = $("name");
  const password = $("password");
  const status = $("auth-status");
  let role = adminLogin ? "Admin" : "Student";
  let registering = false;

  function update() {
    const title = registering ? "Đăng ký học sinh" : adminLogin ? "Đăng nhập quản trị" : "Đăng nhập";
    $("auth-title").textContent = title;
    $("auth-submit").textContent = registering ? "Tạo tài khoản" : "Đăng nhập";
    $("auth-roles").hidden = registering || adminLogin;
    $("auth-switch").hidden = role !== "Student";
    $("name-field").hidden = !registering;
    $("teacher-hint").hidden = role !== "Teacher";
    $("switch-auth").textContent = registering ? "Quay lại đăng nhập" : "Đăng ký tài khoản học sinh";
    name.required = registering;
    password.minLength = registering ? 8 : 0;
    password.autocomplete = registering ? "new-password" : "current-password";
    roleButtons.forEach((button) => button.setAttribute("aria-pressed", String(button.dataset.role === role)));
    status.textContent = "";
  }

  roleButtons.forEach((button) => button.addEventListener("click", () => {
    role = button.dataset.role;
    update();
  }));
  $("switch-auth").addEventListener("click", () => {
    registering = !registering;
    update();
    (registering ? name : $("email")).focus();
  });

  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    const email = $("email").value.trim();
    const enteredRole = role;
    const creating = registering;
    const button = $("auth-submit");
    button.disabled = true;
    $("switch-auth").disabled = true;
    roleButtons.forEach((item) => { item.disabled = true; });
    status.classList.remove("error");
    status.textContent = "Đang xác thực…";
    try {
      const user = creating
        ? await register(email, password.value, name.value.trim())
        : await login(email, password.value);
      if (user.role !== enteredRole && user.role !== "Admin") {
        clearSession();
        throw new Error(user.role === "Teacher" ? "Hãy chọn đăng nhập Giáo viên." : "Hãy chọn đăng nhập Học sinh.");
      }
      moveToWorkspace(user);
    } catch (error) {
      status.classList.add("error");
      status.textContent = error.message;
    } finally {
      button.disabled = false;
      $("switch-auth").disabled = false;
      roleButtons.forEach((item) => { item.disabled = false; });
    }
  });

  update();
})();
