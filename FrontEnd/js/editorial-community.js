function initializeEditorialCommunity({ el, showStatus, errorMessage }) {
  const $ = (id) => document.getElementById(id);
  const route = "/api/v1/auth/community/posts";
  const postForm = $("community-post-form");
  const commentForm = $("community-comment-form");
  const editDialog = $("community-edit-dialog");
  const editForm = $("community-edit-form");
  const editFields = editForm.querySelector("fieldset");
  const editClose = $("community-edit-close");
  const postList = $("community-posts");
  const postDetail = $("community-thread-post");
  const commentSection = $("community-thread-comments");
  const commentList = $("community-comments");
  const audienceNames = {
    Everyone: "Tất cả học sinh và giáo viên",
    Students: "Chỉ học sinh",
    Teachers: "Chỉ giáo viên",
    Selected: "Những người được chọn",
  };
  const dateFormat = new Intl.DateTimeFormat("vi-VN", { dateStyle: "short", timeStyle: "short" });
  const imageUrls = new Set();
  let activePost = null;
  let feedPage = 1;
  let commentPage = 1;
  let feedRequest = 0;
  let threadRequest = 0;
  let deletingPost = null;
  let editing = null;

  function button(text, className, action) {
    const control = el("button", text, className);
    control.type = "button";
    control.addEventListener("click", action);
    return control;
  }

  function authorLine(author, timestamp) {
    const role = author.role === "Teacher" ? "Giáo viên" : "Học sinh";
    const metadata = el("p", undefined, "community-meta");
    const time = el("time", dateFormat.format(new Date(timestamp)));
    time.dateTime = timestamp;
    metadata.append(el("strong", author.name), ` · ${role} · `, time);
    return metadata;
  }

  function viewCount(post) {
    return `${(post.viewCount ?? 0).toLocaleString("vi-VN")} lượt xem`;
  }

  function updatePagination(id, page, hasMore) {
    const pagination = $(id);
    pagination.hidden = page === 1 && !hasMore;
    pagination.querySelector('[data-page-step="-1"]').hidden = page === 1;
    pagination.querySelector('[data-page-step="1"]').hidden = !hasMore;
    pagination.querySelector("span").textContent = `Trang ${page}`;
  }

  async function loadFeed(page = feedPage, focus = false, notice = "") {
    const request = ++feedRequest;
    showStatus("community-feed-status", "Đang tải bài đăng…");
    try {
      const { items, hasMore } = await apiFetch(`${route}?page=${page}`);
      if (request !== feedRequest) return;
      feedPage = page;
      postList.replaceChildren(...items.map((post) => {
        const row = el("li");
        const title = button(post.title, "community-post-link", () => loadThread(post.id, 1, "post"));
        row.append(title, authorLine(post.author, post.createdAt),
          el("p", `${audienceNames[post.audience]} · ${post.commentCount} bình luận · ${viewCount(post)}`, "community-audience"));
        return row;
      }));
      updatePagination("community-feed-pages", page, hasMore);
      showStatus("community-feed-status", notice || (items.length ? "" : "Chưa có bài đăng trên trang này."));
      if (focus && !$("community").hidden && !activePost) $("community-feed-title").focus();
    } catch (error) {
      if (request === feedRequest) showStatus("community-feed-status", errorMessage(error), true);
    }
  }

  function clearImages() {
    imageUrls.forEach((url) => URL.revokeObjectURL(url));
    imageUrls.clear();
  }

  async function fetchFile(file, postId, row, control, preview) {
    const status = row.querySelector(".community-file-status");
    const imageSlot = row.querySelector(".community-image");
    const image = imageSlot?.querySelector("img");
    if (preview && image) {
      imageUrls.delete(image.src);
      URL.revokeObjectURL(image.src);
      imageSlot.replaceChildren();
      control.textContent = "Xem ảnh";
      control.setAttribute("aria-expanded", "false");
      return;
    }
    control.disabled = true;
    status.textContent = "Đang tải tệp…";
    try {
      const response = await fetch(`${API_BASE}${route}/${postId}/files/${file.id}`, {
        headers: { Authorization: `Bearer ${getToken()}` },
        redirect: "manual",
        cache: "no-store",
      });
      if (response.status === 401 && !response.headers.get("content-type")?.startsWith("text/plain")) {
        signOut();
        return;
      }
      if (!response.ok) throw new Error("Chưa tải được tệp. Hãy thử lại hoặc làm mới bài đăng.");
      const blob = await response.blob();
      if (!row.isConnected || activePost !== postId) return;
      const url = URL.createObjectURL(blob);
      if (preview) {
        imageUrls.add(url);
        const picture = el("img");
        picture.src = url;
        picture.alt = file.fileName;
        picture.addEventListener("error", () => {
          imageUrls.delete(url);
          URL.revokeObjectURL(url);
          imageSlot.replaceChildren();
          control.textContent = "Xem ảnh";
          control.setAttribute("aria-expanded", "false");
          status.textContent = "Không mở được ảnh. Bạn có thể tải tệp về để kiểm tra.";
        }, { once: true });
        imageSlot.append(picture);
        control.textContent = "Ẩn ảnh";
        control.setAttribute("aria-expanded", "true");
      } else {
        const link = el("a");
        link.href = url;
        link.download = file.fileName;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
      }
      status.textContent = "";
    } catch (error) {
      status.textContent = errorMessage(error);
    } finally {
      control.disabled = false;
    }
  }

  function appendContents(container, text, files, postId) {
    if (text) container.append(el("p", text, "community-message"));
    if (!files.length) return;
    const fileList = el("ul", undefined, "community-files");
    for (const file of files) {
      const row = el("li");
      const download = button("Tải tệp", "small-button", () => fetchFile(file, postId, row, download, false));
      download.setAttribute("aria-label", `Tải tệp ${file.fileName}`);
      row.append(el("span", file.fileName, "community-file-name"), download);
      if (file.contentType.startsWith("image/")) {
        const preview = button("Xem ảnh", "small-button", () => fetchFile(file, postId, row, preview, true));
        preview.setAttribute("aria-expanded", "false");
        row.append(preview, el("div", undefined, "community-image"));
      }
      const status = el("p", undefined, "status community-file-status");
      status.setAttribute("role", "status");
      row.append(status);
      fileList.append(row);
    }
    container.append(fileList);
  }

  function renderThread(thread, page) {
    const { post, text, canDelete, files, comments } = thread;
    clearImages();
    const header = el("header", undefined, "community-thread-post-head");
    const heading = el("div");
    const title = el("h2", post.title);
    title.id = "community-active-title";
    title.tabIndex = -1;
    heading.append(title, authorLine(post.author, post.createdAt),
      el("p", `${audienceNames[post.audience]} · ${viewCount(post)}`, "community-audience"));
    header.append(heading);
    if (canDelete) {
      const actions = el("div", undefined, "source-actions");
      actions.append(button("Sửa bài", "small-button", () => openEditor(thread)));
      const remove = button("Xoá bài", "small-button community-delete", () => deletePost(post.id, remove));
      remove.disabled = deletingPost === post.id;
      actions.append(remove);
      header.append(actions);
    }
    postDetail.replaceChildren(header);
    appendContents(postDetail, text, files, post.id);
    commentList.replaceChildren(...comments.items.map((comment) => {
      const row = el("li");
      const heading = el("div", undefined, "community-section-head");
      heading.append(authorLine(comment.author, comment.createdAt));
      if (comment.canManage) {
        const actions = el("div", undefined, "source-actions");
        const remove = button("Xoá bình luận", "small-button community-delete", () =>
          deleteComment(post.id, comment.id, comments.items.length === 1 ? Math.max(1, page - 1) : page, remove));
        actions.append(button("Sửa bình luận", "small-button", () => openEditor(thread, comment)), remove);
        heading.append(actions);
      }
      row.append(heading);
      appendContents(row, comment.text, comment.files, post.id);
      return row;
    }));
    updatePagination("community-comment-pages", page, comments.hasMore);
    $("community-no-comments").hidden = comments.items.length > 0 || page > 1;
    postDetail.hidden = false;
    commentSection.hidden = false;
  }

  async function loadThread(id, page = 1, focus = "", notice = "") {
    const request = ++threadRequest;
    if (activePost !== id) {
      resetForm(commentForm);
      showStatus("community-comment-status", "");
      postDetail.hidden = true;
      commentSection.hidden = true;
    }
    activePost = id;
    $("community-feed").hidden = true;
    $("community-thread").hidden = false;
    showStatus("community-thread-status", "Đang tải bài đăng…");
    try {
      const data = await apiFetch(`${route}/${id}?page=${page}&countView=${focus === "post"}`);
      if (request !== threadRequest) return;
      commentPage = page;
      renderThread(data, page);
      showStatus("community-thread-status", notice);
      if (focus && !$("community").hidden) {
        $(focus === "post" ? "community-active-title" : "community-comments-title").focus();
      }
    } catch (error) {
      if (request !== threadRequest) return;
      if (error.status === 404 || error.status === 403) {
        clearImages();
        postDetail.replaceChildren();
        commentList.replaceChildren();
        postDetail.hidden = true;
        commentSection.hidden = true;
      }
      showStatus("community-thread-status", errorMessage(error), true);
      if (focus === "post" && !$("community").hidden) $("community-back").focus();
    }
  }

  function updateEmailField(audience, field, input) {
    const selected = audience.value === "Selected";
    field.hidden = !selected;
    input.disabled = !selected;
    input.required = selected;
  }

  function toggleEditEmailField() {
    updateEmailField($("community-edit-audience"), $("community-edit-email-field"), $("community-edit-emails"));
  }

  function openEditor(thread, comment = null) {
    const post = thread.post;
    editing = { postId: post.id, commentId: comment?.id ?? null };
    $("community-edit-title").textContent = comment ? "Sửa bình luận" : "Sửa bài đăng";
    $("community-edit-post-fields").hidden = Boolean(comment);
    const title = $("community-edit-post-title");
    title.value = post.title;
    title.required = !comment;
    $("community-edit-audience").value = comment ? "Everyone" : post.audience;
    $("community-edit-emails").value = comment ? "" : (thread.readerEmails ?? []).join("\n");
    toggleEditEmailField();
    const text = $("community-edit-text");
    text.value = comment ? comment.text : thread.text;
    showStatus("community-edit-status", "");
    editDialog.showModal();
    (comment ? text : title).focus();
  }

  $("community-edit-audience").addEventListener("change", toggleEditEmailField);
  editClose.addEventListener("click", () => editDialog.close());
  editDialog.addEventListener("cancel", (event) => {
    if (editFields.disabled) event.preventDefault();
  });
  editForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (editFields.disabled || !editing) return;
    const { postId, commentId } = editing;
    const body = { text: $("community-edit-text").value };
    const path = commentId ? `${route}/${postId}/comments/${commentId}` : `${route}/${postId}`;
    if (!commentId) Object.assign(body, {
      title: $("community-edit-post-title").value,
      audience: $("community-edit-audience").value,
      emails: $("community-edit-emails").value,
    });
    editClose.disabled = editFields.disabled = true;
    showStatus("community-edit-status", "Đang lưu thay đổi…");
    try {
      await apiFetch(path, { method: "PUT", body });
      editDialog.close();
      if (activePost === postId) await loadThread(postId, commentPage, "", "Đã lưu thay đổi.");
    } catch (error) {
      showStatus("community-edit-status", errorMessage(error), true);
    } finally {
      editClose.disabled = editFields.disabled = false;
    }
  });

  async function deleteComment(postId, commentId, page, control) {
    if (!window.confirm("Xoá bình luận này cùng các tệp đính kèm?")) return;
    control.disabled = true;
    try {
      await apiFetch(`${route}/${postId}/comments/${commentId}`, { method: "DELETE" });
      if (activePost === postId) await loadThread(postId, page, "", "Đã xoá bình luận.");
    } catch (error) {
      if (activePost === postId) showStatus("community-thread-status", errorMessage(error), true);
    } finally {
      control.disabled = false;
    }
  }

  function showFeed(page = feedPage, notice = "") {
    activePost = null;
    threadRequest++;
    clearImages();
    postDetail.replaceChildren();
    commentList.replaceChildren();
    $("community-thread").hidden = true;
    $("community-feed").hidden = false;
    if (!$("community").hidden) $("community-feed-title").focus();
    loadFeed(page, false, notice);
  }

  async function deletePost(id, control) {
    if (deletingPost || !window.confirm("Xoá bài đăng cùng toàn bộ bình luận và tệp đính kèm?")) return;
    deletingPost = id;
    control.disabled = true;
    showStatus("community-thread-status", "Đang xoá bài…");
    try {
      await apiFetch(`${route}/${id}`, { method: "DELETE" });
      if (activePost === id) showFeed(1, "Đã xoá bài đăng.");
      else if (!activePost) loadFeed(1, false, "Đã xoá bài đăng.");
    } catch (error) {
      if (activePost === id) showStatus("community-thread-status", errorMessage(error), true);
    } finally {
      deletingPost = null;
      control.disabled = false;
      const currentControl = postDetail.querySelector(".community-delete");
      if (activePost === id && currentControl) currentControl.disabled = false;
    }
  }

  function toggleEmailField() {
    updateEmailField($("community-audience"), $("community-email-field"), $("community-emails"));
  }

  function showSelectedFiles(input) {
    const names = Array.from(input.files, (file) => file.name);
    input.closest(".community-picker").querySelector(".community-file-name").textContent =
      names.join(", ") || "Chưa chọn tệp";
  }

  function resetForm(form) {
    form.reset();
    showSelectedFiles(form.querySelector('input[type="file"]'));
  }

  async function submit(form, statusId, path, success, isCurrent = () => true) {
    const fields = form.querySelector("fieldset");
    if (fields.disabled) return;
    const data = new FormData(form);
    const files = [...form.querySelector('input[type="file"]').files];
    if (!data.get("text").trim() && !files.length) {
      showStatus(statusId, "Hãy nhập nội dung hoặc đính kèm tệp.", true);
      return;
    }
    if (files.length > 3 || files.reduce((total, file) => total + file.size, 0) > 5 * 1024 * 1024) {
      showStatus(statusId, "Có thể đính kèm tối đa 3 tệp với tổng dung lượng 5 MB.", true);
      return;
    }
    if (!files.length) data.delete("files");

    fields.disabled = true;
    showStatus(statusId, "Đang gửi…");
    try {
      const result = await apiFetch(path, { method: "POST", body: data });
      if (isCurrent()) {
        resetForm(form);
        showStatus(statusId, "");
        await success(result);
      }
    } catch (error) {
      if (isCurrent()) showStatus(statusId, errorMessage(error), true);
    } finally {
      fields.disabled = false;
    }
  }

  $("community-audience").addEventListener("change", toggleEmailField);
  $("community").querySelectorAll('input[type="file"]').forEach((input) => {
    input.addEventListener("change", () => showSelectedFiles(input));
  });
  $("community-refresh").addEventListener("click", () => loadFeed());
  $("community-refresh-comments").addEventListener("click", () => loadThread(activePost, commentPage));
  $("community-back").addEventListener("click", () => showFeed());
  $("community-feed-pages").querySelectorAll("[data-page-step]").forEach((control) => {
    control.addEventListener("click", () => loadFeed(feedPage + Number(control.dataset.pageStep), true));
  });
  $("community-comment-pages").querySelectorAll("[data-page-step]").forEach((control) => {
    control.addEventListener("click", () => loadThread(activePost, commentPage + Number(control.dataset.pageStep), "comments"));
  });
  postForm.addEventListener("submit", (event) => {
    event.preventDefault();
    submit(postForm, "community-post-status", route, ({ id }) => {
      toggleEmailField();
      $("community-compose").open = false;
      feedPage = 1;
      return loadThread(id, 1, "post");
    });
  });
  commentForm.addEventListener("submit", (event) => {
    event.preventDefault();
    const id = activePost;
    submit(commentForm, "community-comment-status", `${route}/${id}/comments`, async () => {
      showStatus("community-comment-status", "Đã gửi bình luận.");
      await loadThread(id);
    }, () => activePost === id);
  });

  return {
    open() {
      if (activePost) loadThread(activePost, commentPage);
      else loadFeed();
    },
  };
}
