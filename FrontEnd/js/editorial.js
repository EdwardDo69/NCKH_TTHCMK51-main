(() => {
  const user = getSession()?.user;
  if (!user) {
    clearSession();
    window.location.replace("./auth.html");
    return;
  }
  if (user.role === "Admin") {
    window.location.replace("./admin/quan-tri-he-thong.html");
    return;
  }

  const isTeacher = user.role === "Teacher";
  const $ = (id) => document.getElementById(id);
  const { el, showReview, showChat, sourceLink } = editorialResult;
  const route = "/api/v1/ai/editorial";
  const prompt = $("prompt");
  const fileInput = $("document-file");
  const send = $("send");
  const messages = $("messages");
  const savedConversations = $("saved-conversations");
  const sidebar = $("workspace-menu");
  const menuToggle = $("menu-toggle");
  const narrowScreen = window.matchMedia("(max-width: 740px)");
  const deleteConversation = $("delete-conversation");
  const profileFields = $("profile-fields");
  const avatarFields = $("profile-avatar-fields");
  const drafts = { chat: "", review: "" };
  const viewTitles = {
    chat: "Hỏi đáp và tra cứu",
    review: "Thẩm định văn bản",
    library: "Kho tài liệu nguồn",
    community: "Cộng đồng bàn luận",
    guide: "Hướng dẫn sử dụng",
    profile: "Trang cá nhân",
  };
  const panels = ["library", "profile", "community", "guide"];
  const community = initializeEditorialCommunity({ el, showStatus, errorMessage });
  const files = { chat: null, review: null };
  const history = [];
  let chatDocument = null;
  let activeConversation = null;
  let conversations = [];
  let keepingNewConversation = false;
  let refreshingConversations = false;
  let mode = "chat";
  let busy = false;
  let libraryLoading = false;
  const deletedSources = new Set();
  let sourceReaderRequest = 0;
  let openedSource = null;
  let profileBusy = false;
  let profileEmail = "";

  $("account-name").textContent = user.name || user.email;
  $("account-role").textContent = isTeacher ? "Giáo viên" : "Học sinh";
  renderAvatar(user);
  $("source-form").hidden = !isTeacher;
  $("threshold-form").hidden = !isTeacher;
  $("signout").addEventListener("click", signOut);

  function setMenuOpen(open) {
    if (!open && sidebar.contains(document.activeElement)) menuToggle.focus();
    sidebar.hidden = !open;
    $("workspace").classList.toggle("sidebar-collapsed", !open);
    menuToggle.setAttribute("aria-expanded", String(open));
    const label = open ? "Thu gọn menu" : "Mở menu";
    menuToggle.setAttribute("aria-label", label);
    menuToggle.title = label;
  }

  function closeMenuOnNarrowScreen() {
    if (narrowScreen.matches) setMenuOpen(false);
  }

  setMenuOpen(!narrowScreen.matches);
  narrowScreen.addEventListener("change", (event) => setMenuOpen(!event.matches));
  menuToggle.addEventListener("click", () => {
    const opening = sidebar.hidden;
    setMenuOpen(opening);
    if (opening) sidebar.querySelector(".brand").focus();
  });
  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && !sidebar.hidden && (sidebar.contains(event.target) || event.target === menuToggle)) {
      setMenuOpen(false);
    }
  });

  function checkActiveAccount() {
    if (getSession()?.user?.id === user.id) return;
    $("workspace").hidden = true;
    window.location.replace("./auth.html");
  }

  window.addEventListener("pageshow", checkActiveAccount);
  window.addEventListener("storage", (event) => {
    if (event.key === STORAGE_KEYS.user || event.key === STORAGE_KEYS.token || event.key === null) checkActiveAccount();
  });

  function showStatus(id, text, isError = false) {
    const element = $(id);
    element.textContent = text;
    element.classList.toggle("error", isError);
  }

  function errorMessage(error) {
    if (error.retryAfterSeconds) return `${error.message} Thử lại sau khoảng ${Math.ceil(error.retryAfterSeconds)} giây.`;
    return error.message || "Đã xảy ra lỗi. Vui lòng thử lại.";
  }

  function setMode(next) {
    if (mode in drafts) drafts[mode] = prompt.value;
    const entering = mode !== next;
    mode = next;
    const inConversation = next in drafts;
    const reviewing = next === "review";
    document.querySelectorAll("[data-mode]").forEach((button) => {
      button.setAttribute("aria-pressed", String(button.dataset.mode === mode));
    });
    ["conversation", "composer-wrap", "conversation-tools", "conversation-status"].forEach((id) => {
      $(id).hidden = !inConversation;
    });
    panels.forEach((id) => { $(id).hidden = next !== id; });
    $("view-title").textContent = viewTitles[next];
    if (!inConversation) {
      if (next === "profile" && entering) loadProfile();
      if (next === "library") loadLibrary();
      if (next === "community" && entering) community.open();
      $(`${next}-title`).focus();
      return;
    }
    prompt.value = drafts[next];
    $("welcome-title").textContent = viewTitles[next];
    $("welcome-description").textContent = reviewing
      ? "Dán nội dung hoặc đính kèm tài liệu để thẩm định bài viết theo sáu tiêu chí."
      : "Đặt câu hỏi về Đảng, tra cứu văn kiện hoặc đính kèm bài viết để hỏi về nội dung.";
    $("starters").hidden = reviewing;
    if (reviewing) prompt.removeAttribute("maxlength");
    else prompt.maxLength = 4000;
    refreshAttachment();
    $("prompt-label").textContent = reviewing ? "Văn bản cần thẩm định" : "Câu hỏi";
    send.textContent = reviewing ? "Thẩm định" : "Gửi câu hỏi";
    showStatus("composer-status", "Hãy kiểm tra lại nguồn trước khi sử dụng kết quả.");
  }

  function renderProfile(profile) {
    profileEmail = profile.email;
    $("profile-name").value = profile.name;
    $("profile-birth-date").value = profile.ngaySinh ?? "";
    $("profile-phone").value = profile.soDienThoai ?? "";
    $("profile-email").value = profileEmail;
    $("account-name").textContent = profile.name || profileEmail;
    renderAvatar(profile);
  }

  function renderAvatar(profile) {
    const lastWord = (profile.name || profile.email || "").trim().split(/\s+/).at(-1);
    const initial = Array.from(lastWord || "?")[0].toLocaleUpperCase("vi-VN");
    let url = null;
    if (profile.avatarUrl) {
      try {
        const value = new URL(profile.avatarUrl, API_BASE);
        if (value.protocol === "https:" || value.protocol === "http:") url = value.href;
      } catch {}
    }
    for (const id of ["account-avatar", "profile-avatar"]) {
      const image = $(id);
      const fallback = $(`${id}-initial`);
      fallback.textContent = initial;
      fallback.hidden = Boolean(url);
      image.hidden = !url;
      image.onerror = () => {
        image.hidden = true;
        fallback.hidden = false;
      };
      if (url) image.src = url;
      else image.removeAttribute("src");
    }
  }

  function setProfileControlsDisabled(disabled) {
    profileFields.disabled = disabled;
    avatarFields.disabled = disabled;
  }

  async function loadProfile() {
    if (profileBusy) return;
    profileBusy = true;
    setProfileControlsDisabled(true);
    $("profile-retry").hidden = true;
    showStatus("profile-status", "Đang tải thông tin…");
    try {
      renderProfile(await getProfile());
      setProfileControlsDisabled(false);
      showStatus("profile-status", "");
    } catch (error) {
      showStatus("profile-status", errorMessage(error), true);
      $("profile-retry").hidden = false;
    } finally {
      profileBusy = false;
    }
  }

  $("profile-retry").addEventListener("click", loadProfile);
  $("profile-birth-date").max = new Date().toISOString().slice(0, 10);
  $("profile-form").addEventListener("submit", async (event) => {
    event.preventDefault();
    if (profileBusy || profileFields.disabled) return;
    const name = $("profile-name").value.trim();
    if (!name) {
      showStatus("profile-status", "Hãy nhập họ và tên.", true);
      $("profile-name").focus();
      return;
    }
    const email = $("profile-email").value.trim().toLowerCase();
    profileBusy = true;
    setProfileControlsDisabled(true);
    showStatus("profile-status", "Đang lưu…");
    try {
      const updated = await updateProfile({
        name,
        email: email === profileEmail ? undefined : email,
        ngaySinh: $("profile-birth-date").value,
        soDienThoai: $("profile-phone").value.trim(),
      });
      const emailChanged = updated.email !== profileEmail;
      renderProfile(updated);
      showStatus("profile-status", emailChanged ? "Đã lưu. Dùng email mới khi đăng nhập lại." : "Đã lưu thay đổi.");
    } catch (error) {
      showStatus("profile-status", errorMessage(error), true);
    } finally {
      profileBusy = false;
      setProfileControlsDisabled(false);
    }
  });

  $("profile-avatar-form").addEventListener("submit", async (event) => {
    event.preventDefault();
    if (profileBusy || avatarFields.disabled) return;
    const input = $("profile-avatar-file");
    const file = input.files[0];
    if (!file) return;
    if (!["image/jpeg", "image/png", "image/webp"].includes(file.type) || !file.size || file.size > 5 * 1024 * 1024) {
      showStatus("profile-avatar-status", "Hãy chọn ảnh JPG, PNG hoặc WebP có dung lượng tối đa 5 MB.", true);
      return;
    }
    profileBusy = true;
    setProfileControlsDisabled(true);
    showStatus("profile-avatar-status", "Đang lưu ảnh đại diện…");
    try {
      renderAvatar(await uploadAvatar(file));
      input.value = "";
      showStatus("profile-avatar-status", "Đã lưu ảnh đại diện.");
    } catch (error) {
      showStatus("profile-avatar-status", errorMessage(error), true);
    } finally {
      profileBusy = false;
      setProfileControlsDisabled(false);
    }
  });

  function addMessage(userMessage, label, text, container = messages) {
    const message = el("article", undefined, userMessage ? "message user-message" : "message assistant-message");
    message.append(el("p", label, "message-head"));
    if (text) message.append(el("p", text, "message-text"));
    container.append(message);
    if (container === messages) {
      $("empty-state").hidden = true;
      scrollToBottom();
    }
    return message;
  }

  function scrollToBottom() {
    const conversation = $("conversation");
    conversation.scrollTop = conversation.scrollHeight;
  }

  function fileError(file) {
    if (!/\.(docx?|pdf)$/i.test(file.name)) return "Hãy chọn tệp DOC, DOCX hoặc PDF.";
    if (!file.size || file.size > 10 * 1024 * 1024) return "Tệp phải có nội dung và không vượt quá 10 MB.";
    return "";
  }

  function refreshAttachment() {
    if (!(mode in drafts)) return;
    const file = files[mode];
    const documentName = mode === "chat" ? chatDocument?.fileName : null;
    $("attachment").hidden = !file && !documentName;
    $("attachment-name").textContent = file?.name || (documentName ? `Đang hỏi về: ${documentName}` : "");
    prompt.placeholder = mode === "review" ? "Dán bài viết hoặc đính kèm tài liệu…" :
      file || documentName ? "Bạn muốn hỏi gì về bài viết này?" : "Đặt câu hỏi hoặc đính kèm bài viết…";
  }

  function useChatDocument(document) {
    if (chatDocument?.id !== document?.id) history.length = 0;
    chatDocument = document ?? null;
    files.chat = null;
    refreshAttachment();
  }

  function renderReview(parent, report) {
    showReview(parent, report);
    if (!report.document) return;
    const followUp = el("button", "Hỏi về bài này", "small-button form-action");
    followUp.type = "button";
    followUp.addEventListener("click", () => {
      if (busy) return;
      useChatDocument(report.document);
      setMode("chat");
      prompt.focus();
    });
    parent.append(followUp);
  }

  function setConversationBusy(value) {
    busy = value;
    send.disabled = value;
    fileInput.disabled = value;
    $("remove-file").disabled = value;
    $("new-chat").disabled = value;
    document.querySelectorAll("[data-start-session]").forEach((button) => { button.disabled = value; });
    savedConversations.querySelectorAll("button").forEach((button) => { button.disabled = value; });
    deleteConversation.disabled = value || !activeConversation;
  }

  function renderConversationList() {
    const focusedId = document.activeElement?.dataset.conversationId;
    const scroll = savedConversations.scrollTop;
    const fragment = document.createDocumentFragment();
    let focusTarget;
    for (const info of conversations) {
      const item = el("li");
      const button = el("button", info.title, "nav-item");
      button.type = "button";
      button.title = info.title;
      button.dataset.conversationId = info.id;
      button.disabled = busy;
      if (info.id === activeConversation?.id) button.setAttribute("aria-current", "true");
      if (info.id === focusedId) focusTarget = button;
      item.append(button);
      fragment.append(item);
    }
    savedConversations.replaceChildren(fragment);
    savedConversations.hidden = !conversations.length;
    savedConversations.scrollTop = scroll;
    if (!busy) focusTarget?.focus({ preventScroll: true });
  }

  function resetConversation() {
    messages.replaceChildren();
    history.length = 0;
    drafts.chat = "";
    drafts.review = "";
    prompt.value = "";
    files.review = null;
    useChatDocument(null);
    $("empty-state").hidden = false;
    activeConversation = null;
  }

  function chatDisplay(message, fileName) {
    return fileName ? `${message}\n\nTài liệu · ${fileName}` : message;
  }

  function rememberChat(message, answer) {
    history.push({ role: "user", content: message }, { role: "assistant", content: answer.answer });
    if (history.length > 8) history.splice(0, history.length - 8);
  }

  function renderConversation(conversation, keepMode = false) {
    resetConversation();
    keepingNewConversation = false;
    activeConversation = conversation.info;
    const fragment = document.createDocumentFragment();
    for (const exchange of conversation.exchanges) {
      const { message, review, chat } = exchange;
      const attached = (review ?? chat).document;
      if (chatDocument?.id !== attached?.id) history.length = 0;
      chatDocument = attached;
      const sent = addMessage(true, review ? "Bạn · Thẩm định" : "Bạn",
        review ? message : chatDisplay(message, attached?.fileName), fragment);
      addDocumentActions(sent, conversation.info.id, attached);
      const response = addMessage(false, "Trợ lý Chính luận", undefined, fragment);
      if (review) renderReview(response, review);
      else {
        showChat(response, chat);
        rememberChat(message, chat);
      }
    }
    messages.append(fragment);
    $("empty-state").hidden = Boolean(conversation.exchanges.length);
    if (mode in drafts) setMode(keepMode ? mode : conversation.exchanges.at(-1)?.review ? "review" : "chat");
    scrollToBottom();
    renderConversationList();
  }

  async function openConversation(id, navigate = false) {
    const conversation = await apiFetch(`${route}/conversations/${id}`);
    if (navigate && !(mode in drafts)) setMode("chat");
    renderConversation(conversation);
  }

  async function loadConversations() {
    setConversationBusy(true);
    prompt.disabled = true;
    showStatus("conversation-status", "Đang tải cuộc trò chuyện đã lưu…");
    try {
      conversations = await apiFetch(`${route}/conversations`);
      if (conversations.length) await openConversation(conversations[0].id);
      showStatus("conversation-status", "");
    } catch (error) {
      showStatus("conversation-status", `Chưa tải được lịch sử. ${errorMessage(error)}`, true);
    } finally {
      renderConversationList();
      prompt.disabled = false;
      setConversationBusy(false);
    }
  }

  function hasUnsentContent() {
    return Boolean(prompt.value.trim() || files.chat || files.review ||
      Object.entries(drafts).some(([draftMode, draft]) => draftMode !== mode && draft.trim()));
  }

  async function refreshConversations() {
    if (busy || refreshingConversations || document.hidden) return;
    refreshingConversations = true;
    const current = activeConversation;
    try {
      const latest = await apiFetch(`${route}/conversations`);
      if (busy || current !== activeConversation) return;
      conversations = latest;
      renderConversationList();

      const updated = current ? latest.find((item) => item.id === current.id) : latest[0];
      if (keepingNewConversation || hasUnsentContent()) return;
      if (!updated && current) {
        resetConversation();
        deleteConversation.disabled = true;
        showStatus("conversation-status", "Cuộc trò chuyện đã được xoá ở phiên khác.");
        return;
      }
      if (!updated || updated.updatedAt === current?.updatedAt) return;

      const conversation = await apiFetch(`${route}/conversations/${updated.id}`);
      if (!busy && current === activeConversation && !keepingNewConversation && !hasUnsentContent()) {
        renderConversation(conversation, Boolean(current));
        deleteConversation.disabled = false;
        showStatus("conversation-status", "");
      }
    } catch (error) {
      if (!busy) showStatus("conversation-status", `Chưa đồng bộ được lịch sử. ${errorMessage(error)}`, true);
    } finally {
      refreshingConversations = false;
    }
  }

  window.addEventListener("focus", refreshConversations);
  document.addEventListener("visibilitychange", refreshConversations);

  savedConversations.addEventListener("click", async (event) => {
    const id = event.target.closest("button")?.dataset.conversationId;
    if (busy || !id) return;
    closeMenuOnNarrowScreen();
    if (activeConversation?.id === id && mode in drafts) return;
    setConversationBusy(true);
    prompt.disabled = true;
    showStatus("conversation-status", "Đang mở cuộc trò chuyện…");
    try {
      await openConversation(id, true);
      showStatus("conversation-status", "");
      $("view-title").focus();
    } catch (error) {
      showStatus("conversation-status", errorMessage(error), true);
    } finally {
      prompt.disabled = false;
      setConversationBusy(false);
    }
  });

  deleteConversation.addEventListener("click", async () => {
    if (busy || !activeConversation || !window.confirm("Xoá toàn bộ nội dung cuộc trò chuyện đang mở?")) return;
    setConversationBusy(true);
    prompt.disabled = true;
    showStatus("conversation-status", "Đang xoá cuộc trò chuyện…");
    const { id } = activeConversation;
    try {
      await apiFetch(`${route}/conversations/${id}`, { method: "DELETE" });
      conversations = conversations.filter((item) => item.id !== id);
      resetConversation();
      keepingNewConversation = true;
      setMode("chat");
      renderConversationList();
      showStatus("conversation-status", "Đã xoá cuộc trò chuyện.");
    } catch (error) {
      showStatus("conversation-status", errorMessage(error), true);
    } finally {
      prompt.disabled = false;
      setConversationBusy(false);
    }
  });

  document.querySelectorAll("[data-mode]").forEach((button) => button.addEventListener("click", () => {
    if (sidebar.contains(button)) closeMenuOnNarrowScreen();
    if (button.hasAttribute("data-start-session")) {
      startConversation(button.dataset.mode);
      return;
    }
    setMode(button.dataset.mode);
    if (mode in drafts) prompt.focus();
  }));

  document.querySelectorAll("[data-question]").forEach((button) => button.addEventListener("click", () => {
    setMode("chat");
    prompt.value = button.dataset.question;
    prompt.focus();
  }));
  document.querySelector("[data-start-review]").addEventListener("click", () => {
    setMode("review");
    prompt.focus();
  });
  function startConversation(next) {
    if (busy) return;
    resetConversation();
    keepingNewConversation = true;
    renderConversationList();
    deleteConversation.disabled = true;
    showStatus("conversation-status", "");
    setMode(next);
    prompt.focus();
  }
  $("new-chat").addEventListener("click", () => {
    closeMenuOnNarrowScreen();
    startConversation("chat");
  });

  fileInput.addEventListener("change", () => {
    const file = fileInput.files[0];
    fileInput.value = "";
    if (!file) return;
    const error = fileError(file);
    if (error) {
      showStatus("composer-status", error, true);
      return;
    }
    files[mode] = file;
    refreshAttachment();
    showStatus("composer-status", mode === "review" ? "Tệp sẽ được đọc khi bạn gửi để thẩm định." :
      "Tệp sẽ được dùng để trả lời câu hỏi của bạn trong cuộc trò chuyện này.");
  });
  $("remove-file").addEventListener("click", () => {
    if (mode === "chat" && !files.chat) useChatDocument(null);
    else files[mode] = null;
    refreshAttachment();
    showStatus("composer-status", "Bạn có thể chọn tệp khác.");
    prompt.focus();
  });
  prompt.addEventListener("keydown", (event) => {
    if (event.key === "Enter" && !event.shiftKey && !event.isComposing && mode === "chat") {
      event.preventDefault();
      $("composer").requestSubmit();
    }
  });

  $("composer").addEventListener("submit", async (event) => {
    event.preventDefault();
    if (busy || !(mode in drafts)) return;
    const reviewing = mode === "review";
    const value = prompt.value.trim();
    const file = files[mode];
    if (!value && (!reviewing || !file)) {
      showStatus("composer-status", reviewing ? "Hãy dán văn bản hoặc chọn tệp cần thẩm định." : "Hãy nhập câu hỏi.", true);
      prompt.focus();
      return;
    }
    if (reviewing && value && file) {
      showStatus("composer-status", "Mỗi lượt thẩm định nhận một tệp hoặc một đoạn văn.", true);
      return;
    }
    if (reviewing && value.length > 60000) {
      showStatus("composer-status", "Văn bản vượt quá 60.000 ký tự. Hãy chia thành các phần nhỏ hơn.", true);
      return;
    }

    const requestMode = mode;
    setConversationBusy(true);
    showStatus("conversation-status", "");
    const documentName = file?.name || (!reviewing ? chatDocument?.fileName : null);
    const submitted = reviewing ? file?.name || value : chatDisplay(value, documentName);
    const sent = addMessage(true, reviewing ? "Bạn · Thẩm định" : "Bạn", submitted);
    const received = addMessage(false, "Trợ lý Chính luận");
    const pending = el("p", reviewing ? "Đang đọc và thẩm định văn bản…" : "Đang tìm câu trả lời…", "message-text");
    received.append(pending);
    try {
      let info;
      if (reviewing) {
        const form = new FormData();
        if (file) form.append("file", file);
        else form.append("text", value);
        form.append("saveConversation", "true");
        if (activeConversation) form.append("conversationId", activeConversation.id);
        const report = await apiFetch(`${route}/review`, { method: "POST", body: form });
        pending.remove();
        renderReview(received, report);
        if (report.document) useChatDocument(report.document);
        info = report.conversation;
        files.review = null;
        refreshAttachment();
      } else {
        if (file) {
          pending.textContent = "Đang đọc tệp bài viết…";
          const form = new FormData();
          form.append("file", file);
          useChatDocument(await apiFetch(`${route}/documents`, { method: "POST", body: form }));
          pending.textContent = "Đang đọc bài và đối chiếu kho nguồn…";
        }
        const answer = await apiFetch(`${route}/chat`, {
          method: "POST",
          body: { message: value, history, documentId: chatDocument?.id,
            saveConversation: true, conversationId: activeConversation?.id },
        });
        pending.remove();
        showChat(received, answer);
        rememberChat(value, answer);
        info = answer.conversation;
      }
      if (info) {
        addDocumentActions(sent, info.id, chatDocument);
        keepingNewConversation = false;
        activeConversation = info;
        conversations = [info, ...conversations.filter((item) => item.id !== info.id)];
        renderConversationList();
      }
      if (mode === requestMode && prompt.value.trim() === value) prompt.value = "";
      if (mode !== requestMode && drafts[requestMode].trim() === value) drafts[requestMode] = "";
      if (mode in drafts) {
        const conversation = $("conversation");
        conversation.scrollTop = Math.max(0, sent.offsetTop - conversation.offsetTop - 8);
      }
    } catch (error) {
      if (!reviewing && error.status === 404 && chatDocument) useChatDocument(null);
      pending.textContent = errorMessage(error);
      pending.classList.add("error");
      received.replaceChildren(el("p", "Trợ lý Chính luận", "message-head"), pending);
      scrollToBottom();
    } finally {
      setConversationBusy(false);
    }
  });

  async function loadLibrary() {
    if (libraryLoading) return;
    libraryLoading = true;
    showStatus("library-status", "Đang tải danh sách…");
    try {
      const data = await apiFetch(`${route}/sources`);
      if (isTeacher) {
        $("cited-threshold").value = data.thresholds.citedPercent;
        $("uncredited-threshold").value = data.thresholds.uncreditedPercent;
        $("threshold-form").querySelector("button[type=submit]").disabled = false;
      }
      const list = $("source-list");
      list.replaceChildren();
      for (const source of data.sources) {
        if (deletedSources.has(source.id)) continue;
        const row = el("li", undefined, "source-row");
        row.dataset.sourceId = source.id;
        const description = el("div");
        const kind = source.kind === "official" ? "Văn kiện đối chiếu" : "Tài liệu tham khảo";
        const date = new Intl.DateTimeFormat("vi-VN", { dateStyle: "medium" }).format(new Date(source.indexedAt));
        const views = el("span", sourceViewCount(source.viewCount));
        const metadata = el("p");
        metadata.append(`${kind} · ${date} · `, views);
        description.append(el("strong", source.title, "source-display-title"), metadata);
        const actions = el("div", undefined, "source-actions");
        const read = el("button", "Đọc tài liệu", "small-button");
        read.type = "button";
        read.addEventListener("click", () => readSource(source, row, views));
        actions.append(read);
        if (isTeacher) {
          if (source.url) actions.append(sourceLink(source, "Liên kết gốc"));
          const download = el("button", "Tải tệp gốc", "small-button");
          download.type = "button";
          download.addEventListener("click", () => downloadSource(source, download));
          const remove = el("button", "Xoá tài liệu", "small-button");
          remove.type = "button";
          remove.addEventListener("click", () => deleteSource(source, remove));
          actions.append(download, remove);
        }
        row.append(description, actions);
        list.append(row);
      }
      showStatus("library-status", list.children.length ? "" : "Chưa có tài liệu nguồn.");
    } catch (error) {
      showStatus("library-status", errorMessage(error), true);
    } finally {
      libraryLoading = false;
    }
  }

  async function deleteSource(source, button) {
    if (!window.confirm(`Chuyển “${source.title}” vào thùng rác? Tài liệu sẽ được gỡ khỏi kho nguồn.`)) return;
    button.disabled = true;
    try {
      await apiFetch(`${route}/sources/${source.id}`, { method: "DELETE" });
      deletedSources.add(source.id);
      $("source-list").querySelector(`[data-source-id="${source.id}"]`)?.remove();
      showStatus("library-status", `Đã chuyển “${source.title}” vào thùng rác.`);
      if (!$("library").hidden) $("library-title").focus({ preventScroll: true });
    } catch (error) {
      showStatus("library-status", errorMessage(error), true);
    } finally {
      button.disabled = false;
    }
  }

  function addDocumentActions(message, conversationId, attached) {
    if (!attached) return;
    message.append(documentActions(conversationId, attached));
  }

  function documentActions(conversationId, attached) {
    const path = `${route}/conversations/${conversationId}/documents/${attached.id}`;
    const actions = el("div", undefined, "source-actions form-action");
    actions.dataset.documentId = attached.id;
    const read = el("button", "Đọc tài liệu", "small-button");
    read.type = "button";
    read.addEventListener("click", () => openReader(attached.fileName, path));
    actions.append(read);
    if (attached.hasOriginal) {
      const download = el("button", "Tải tệp gốc", "small-button");
      download.type = "button";
      download.addEventListener("click", () => downloadDocument(`${path}/download`, attached.fileName, download, "conversation-status"));
      actions.append(download);
    } else if (/\.(docx?|pdf)$/i.test(attached.fileName)) {
      const select = el("input");
      select.type = "file";
      select.accept = attached.fileName.slice(attached.fileName.lastIndexOf("."));
      select.hidden = true;
      const attach = el("button", "Gắn lại tệp gốc", "small-button");
      attach.type = "button";
      attach.addEventListener("click", () => select.click());
      const status = el("p", "Báo cáo này chỉ còn nội dung đã trích xuất.", "result-note");
      status.setAttribute("role", "status");
      select.addEventListener("change", async () => {
        const file = select.files[0];
        select.value = "";
        if (!file) return;
        const error = fileError(file);
        if (error) {
          status.textContent = error;
          return;
        }
        attach.disabled = true;
        status.textContent = "Đang kiểm tra tệp…";
        try {
          const form = new FormData();
          form.append("file", file);
          const restored = await apiFetch(`${path}/original`, { method: "PUT", body: form });
          if (activeConversation?.id !== conversationId) return;
          if (chatDocument?.id === restored.id) chatDocument = restored;
          messages.querySelectorAll(`[data-document-id="${restored.id}"]`).forEach((row) => {
            const updated = documentActions(conversationId, restored);
            row.replaceWith(updated);
            if (row === actions) updated.querySelector("button:last-child").focus();
          });
        } catch (error) {
          status.textContent = errorMessage(error);
        } finally {
          attach.disabled = false;
        }
      });
      actions.append(attach, select, status);
    }
    return actions;
  }

  function sourceViewCount(count) {
    return `${(count ?? 0).toLocaleString("vi-VN")} lượt xem`;
  }

  function readSource(source, row, views) {
    return openReader(source.title, `${route}/sources/${source.id}`, { info: source, row, views });
  }

  async function openReader(title, path, source = null) {
    const request = ++sourceReaderRequest;
    const dialog = $("source-reader");
    openedSource = null;
    $("source-reader-title").textContent = title;
    $("source-reader-views").hidden = true;
    $("source-rename-form").hidden = true;
    $("source-reader-text").hidden = true;
    showStatus("source-reader-status", "Đang tải nội dung…");
    dialog.showModal();
    try {
      const content = await apiFetch(path);
      if (source && content.viewCount != null) source.views.textContent = sourceViewCount(content.viewCount);
      if (!dialog.open || request !== sourceReaderRequest) return;
      openedSource = source;
      $("source-reader-title").textContent = content.title;
      if (source && content.viewCount != null) {
        $("source-reader-views").textContent = sourceViewCount(content.viewCount);
        $("source-reader-views").hidden = false;
      }
      $("source-new-title").value = content.title;
      $("source-reader-text").textContent = content.text;
      $("source-reader-text").hidden = false;
      $("source-reader-text").scrollTop = 0;
      $("source-rename-form").hidden = !isTeacher || !source;
      showStatus("source-reader-status", "");
    } catch (error) {
      if (dialog.open && request === sourceReaderRequest) showStatus("source-reader-status", errorMessage(error), true);
    }
  }

  $("source-reader-close").addEventListener("click", () => $("source-reader").close());
  $("source-reader").addEventListener("close", () => {
    openedSource = null;
    $("source-reader-text").textContent = "";
  });
  $("source-rename-form").addEventListener("submit", async (event) => {
    event.preventDefault();
    if (!isTeacher || !openedSource) return;
    const source = openedSource;
    const input = $("source-new-title");
    const button = event.currentTarget.querySelector('button[type="submit"]');
    if (button.disabled) return;
    input.disabled = button.disabled = true;
    showStatus("source-reader-status", "Đang lưu tên mới…");
    try {
      const updated = await apiFetch(`${route}/sources/${source.info.id}/title`, {
        method: "PUT", body: { title: input.value.trim() },
      });
      source.info.title = updated.title;
      source.row.querySelector(".source-display-title").textContent = updated.title;
      if (openedSource === source) {
        $("source-reader-title").textContent = updated.title;
        input.value = updated.title;
        showStatus("source-reader-status", "Đã lưu tên mới.");
      }
    } catch (error) {
      if (openedSource === source) showStatus("source-reader-status", errorMessage(error), true);
    } finally {
      input.disabled = button.disabled = false;
    }
  });

  function downloadSource(source, button) {
    return downloadDocument(`${route}/sources/${source.id}/download`, source.fileName, button, "library-status");
  }

  async function downloadDocument(path, name, button, status) {
    button.disabled = true;
    try {
      const response = await fetch(`${API_BASE}${path}`, {
        headers: { Authorization: `Bearer ${getToken()}` },
      });
      if (response.status === 401) {
        signOut();
        return;
      }
      if (!response.ok) throw new Error("Chưa tải được tài liệu. Vui lòng thử lại.");
      const url = URL.createObjectURL(await response.blob());
      const anchor = el("a");
      anchor.href = url;
      anchor.download = name;
      anchor.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      showStatus(status, errorMessage(error), true);
    } finally {
      button.disabled = false;
    }
  }

  $("source-form").addEventListener("submit", async (event) => {
    event.preventDefault();
    const file = $("source-file").files[0];
    if (!file) return;
    const error = fileError(file);
    if (error) {
      showStatus("source-status", error, true);
      return;
    }
    const controls = Array.from(event.currentTarget.elements);
    const form = new FormData();
    form.append("file", file);
    form.append("kind", $("source-kind").value);
    form.append("url", $("source-url").value.trim());
    controls.forEach((control) => { control.disabled = true; });
    showStatus("source-status", "Đang gửi tài liệu…");
    try {
      const source = /\.pdf$/i.test(file.name)
        ? await processSourcePdf(form)
        : await apiFetch(`${route}/sources`, { method: "POST", body: form });
      $("source-form").reset();
      showStatus("source-status", `Đã lập chỉ mục “${source.title}”.`);
      await loadLibrary();
    } catch (error) {
      showStatus("source-status", errorMessage(error), true);
    } finally {
      controls.forEach((control) => { control.disabled = false; });
    }
  });

  async function processSourcePdf(form) {
    let job = await apiFetch(`${route}/sources/uploads`, { method: "POST", body: form });
    let previousMessage = "";
    while (job.state !== "complete" && job.state !== "failed") {
      const message = job.state === "queued" ? "Đã nhận PDF. Đang chờ đọc…" : job.scanPages
        ? `Đã nhận dạng chữ trên ${job.pagesRead}/${job.scanPages} trang ảnh.`
        : "Đang đọc PDF và kiểm tra các trang cần nhận dạng chữ…";
      if (previousMessage !== message) showStatus("source-status", message);
      previousMessage = message;
      await new Promise((resolve) => setTimeout(resolve, 4000));
      job = await apiFetch(`${route}/sources/uploads/${job.id}`);
    }
    if (job.state === "failed") throw new Error(job.error || "Chưa đọc được tệp PDF.");
    return job.source;
  }

  $("threshold-form").addEventListener("submit", async (event) => {
    event.preventDefault();
    const button = event.currentTarget.querySelector("button[type=submit]");
    button.disabled = true;
    try {
      await apiFetch(`${route}/sources/thresholds`, {
        method: "PUT",
        body: { citedPercent: $("cited-threshold").valueAsNumber, uncreditedPercent: $("uncredited-threshold").valueAsNumber },
      });
      showStatus("threshold-status", "Đã lưu ngưỡng cho các lượt thẩm định tiếp theo.");
    } catch (error) {
      showStatus("threshold-status", errorMessage(error), true);
    } finally {
      button.disabled = false;
    }
  });

  $("workspace").hidden = false;
  loadConversations();
})();
