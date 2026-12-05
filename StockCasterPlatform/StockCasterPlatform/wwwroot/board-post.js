// ---- 공통 로그인 모달 (다른 페이지의 auth 스크립트와 동일한 구조) ----
(() => {
  const elements = {
    memberButton: document.getElementById("memberButton"),
    modal: document.getElementById("authModal"),
    closeButton: document.getElementById("authCloseButton"),
    authForms: document.getElementById("authForms"),
    accountPanel: document.getElementById("accountPanel"),
    authError: document.getElementById("authError"),
    loginForm: document.getElementById("loginForm"),
    registerForm: document.getElementById("registerForm"),
    logoutButton: document.getElementById("logoutButton"),
    resendVerificationButton: document.getElementById("resendVerificationButton"),
    changePasswordButton: document.getElementById("changePasswordButton"),
    withdrawButton: document.getElementById("withdrawButton"),
    accountTier: document.getElementById("accountTier"),
    adminLink: document.getElementById("adminLink"),
    studioLink: document.getElementById("studioLink")
  };

  let currentUser = null;

  const request = async (url, options = {}) => {
    const response = await fetch(url, {
      ...options,
      headers: { "Content-Type": "application/json", ...(options.headers || {}) }
    });
    const data = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(data.error || "요청을 처리하지 못했습니다.");
    return data;
  };

  const setError = message => {
    elements.authError.textContent = message;
    elements.authError.classList.toggle("hidden", !message);
  };

  const selectTab = tab => {
    document.querySelectorAll("[data-auth-tab]").forEach(button =>
      button.classList.toggle("active", button.dataset.authTab === tab));
    elements.loginForm.classList.toggle("hidden", tab !== "login");
    elements.registerForm.classList.toggle("hidden", tab !== "register");
    document.getElementById("authTitle").textContent = tab === "login" ? "회원 로그인" : "새 회원가입";
    setError("");
  };

  const renderAccountState = () => {
    elements.authForms.classList.toggle("hidden", Boolean(currentUser));
    elements.accountPanel.classList.toggle("hidden", !currentUser);
    if (!currentUser) return;

    document.getElementById("accountName").textContent = currentUser.displayName;
    document.getElementById("accountUsername").textContent = `@${currentUser.username}`;
    document.getElementById("accountAvatar").textContent = currentUser.displayName.slice(0, 2).toUpperCase();
    elements.accountTier.textContent = currentUser.roleLabel
      ? `${currentUser.roleLabel} · ${currentUser.emailVerified ? "이메일 인증 완료" : "이메일 인증 필요"}`
      : currentUser.canWatchReplay
        ? "프리미엄 회원 · 라이브 시청"
        : "무료 회원 · 라이브 시청";
    elements.accountTier.classList.toggle("premium", Boolean(currentUser.canWatchReplay));
    elements.adminLink.classList.toggle("hidden", !currentUser.isAdmin);
    elements.studioLink.classList.toggle("hidden", !["Admin", "Broadcaster"].includes(currentUser.role));
    elements.resendVerificationButton.classList.toggle("hidden", Boolean(currentUser.emailVerified));
  };

  const renderAuth = () => {
    elements.memberButton.textContent = currentUser ? `${currentUser.displayName} 님` : "로그인 · 회원가입";
    elements.memberButton.classList.toggle("signed-in", Boolean(currentUser));
    renderAccountState();
  };

  const showModal = (tab = "login") => {
    if (!currentUser) selectTab(tab);
    renderAccountState();
    elements.modal.classList.remove("hidden");
    elements.modal.setAttribute("aria-hidden", "false");
    document.body.classList.add("modal-open");
    setTimeout(() => {
      const target = currentUser
        ? elements.logoutButton
        : document.getElementById(tab === "register" ? "registerUsername" : "loginUsername");
      target?.focus();
    }, 20);
  };

  const hideModal = () => {
    elements.modal.classList.add("hidden");
    elements.modal.setAttribute("aria-hidden", "true");
    document.body.classList.remove("modal-open");
    setError("");
  };

  elements.memberButton.addEventListener("click", () => showModal("login"));
  elements.closeButton.addEventListener("click", hideModal);
  elements.modal.addEventListener("click", event => { if (event.target === elements.modal) hideModal(); });
  document.addEventListener("keydown", event => { if (event.key === "Escape") hideModal(); });
  document.querySelectorAll("[data-auth-tab]").forEach(button =>
    button.addEventListener("click", () => selectTab(button.dataset.authTab)));
  document.querySelectorAll("[data-open-login]").forEach(button =>
    button.addEventListener("click", () => showModal("login")));
  document.querySelectorAll("[data-open-register]").forEach(button =>
    button.addEventListener("click", () => showModal("register")));

  elements.loginForm.addEventListener("submit", async event => {
    event.preventDefault();
    setError("");
    try {
      const result = await request("/api/auth/login", {
        method: "POST",
        body: JSON.stringify({
          username: document.getElementById("loginUsername").value,
          password: document.getElementById("loginPassword").value
        })
      });
      currentUser = result.user;
      elements.loginForm.reset();
      renderAuth();
      hideModal();
      window.dispatchEvent(new CustomEvent("board:auth-changed", { detail: currentUser }));
    } catch (error) {
      setError(error.message);
    }
  });

  elements.registerForm.addEventListener("submit", async event => {
    event.preventDefault();
    setError("");
    try {
      const result = await request("/api/auth/register", {
        method: "POST",
        body: JSON.stringify({
          username: document.getElementById("registerUsername").value,
          displayName: document.getElementById("registerDisplayName").value,
          email: document.getElementById("registerEmail").value,
          phoneNumber: document.getElementById("registerPhoneNumber").value,
          password: document.getElementById("registerPassword").value,
          termsAccepted: document.getElementById("registerTerms").checked,
          privacyAccepted: document.getElementById("registerPrivacy").checked
        })
      });
      if (result.emailVerificationRequired) {
        elements.registerForm.reset();
        setError(result.message || "이메일 인증 후 로그인해 주세요.");
        selectTab("login");
        return;
      }
      currentUser = result.user;
      elements.registerForm.reset();
      renderAuth();
      hideModal();
      window.dispatchEvent(new CustomEvent("board:auth-changed", { detail: currentUser }));
    } catch (error) {
      setError(error.message);
    }
  });

  elements.logoutButton.addEventListener("click", async () => {
    try {
      await request("/api/auth/logout", { method: "POST", body: "{}" });
    } finally {
      currentUser = null;
      hideModal();
      renderAuth();
      window.dispatchEvent(new CustomEvent("board:auth-changed", { detail: null }));
    }
  });

  elements.resendVerificationButton.addEventListener("click", async () => {
    try {
      const result = await request("/api/auth/resend-verification", { method: "POST", body: "{}" });
      setError(result.message || "인증 이메일을 보냈습니다.");
    } catch (error) { setError(error.message); }
  });

  elements.changePasswordButton.addEventListener("click", async () => {
    const currentPassword = prompt("현재 비밀번호를 입력해 주세요.");
    if (currentPassword === null) return;
    const newPassword = prompt("새 비밀번호를 입력해 주세요. (영문·숫자 포함 8자 이상)");
    if (newPassword === null) return;
    try {
      await request("/api/auth/change-password", {
        method: "POST",
        body: JSON.stringify({ currentPassword, newPassword })
      });
      alert("비밀번호를 변경했습니다.");
    } catch (error) { setError(error.message); }
  });

  elements.withdrawButton.addEventListener("click", async () => {
    const password = prompt("탈퇴를 확인하려면 현재 비밀번호를 입력해 주세요.");
    if (password === null) return;
    if (!confirm("회원 탈퇴 후 계정과 채팅 기록은 복구할 수 없습니다. 계속할까요?")) return;
    try {
      await request("/api/auth/withdraw", { method: "POST", body: JSON.stringify({ password }) });
      currentUser = null;
      hideModal();
      renderAuth();
      alert("회원 탈퇴가 완료되었습니다.");
      window.dispatchEvent(new CustomEvent("board:auth-changed", { detail: null }));
    } catch (error) { setError(error.message); }
  });

  window.addEventListener("load", async () => {
    try {
      const result = await request("/api/auth/me");
      currentUser = result.isAuthenticated ? result.user : null;
    } catch {
      currentUser = null;
    }
    renderAuth();
    window.dispatchEvent(new CustomEvent("board:auth-changed", { detail: currentUser }));
  });
})();

// ---- 게시글 상세 / 댓글 ----
(() => {
  const BOARD_LABELS = { profit: "수익인증게시판", question: "질문게시판" };
  const postId = new URLSearchParams(window.location.search).get("id");

  const elements = {
    card: document.getElementById("postCard"),
    backLink: document.getElementById("postBackLink"),
    commentsSection: document.getElementById("commentsSection"),
    commentsHeading: document.getElementById("commentsHeading"),
    commentList: document.getElementById("commentList"),
    commentFormArea: document.getElementById("commentFormArea")
  };

  const state = { post: null, currentUser: null };

  const escapeHtml = value => String(value)
    .replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;").replaceAll("'", "&#39;");

  const formatDateTime = isoText => {
    const date = new Date(isoText);
    if (Number.isNaN(date.getTime())) return "";
    const pad = value => String(value).padStart(2, "0");
    return `${date.getFullYear()}.${pad(date.getMonth() + 1)}.${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}`;
  };

  const canManage = authorId => Boolean(state.currentUser) &&
    (state.currentUser.id === authorId || state.currentUser.isAdmin);

  if (!postId) {
    elements.card.innerHTML = '<p style="color:#d43a5e; font-size:13px;">게시글 주소가 올바르지 않습니다.</p>';
  } else {
    loadPost();
  }

  async function loadPost() {
    try {
      const response = await fetch(`/api/board/posts/${postId}`);
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.error || "게시글을 찾을 수 없습니다.");
      state.post = data;
      document.title = `${data.title} | 에드가 해외선물아카데미`;
      elements.backLink.href = `/board.html?board=${data.board}`;
      renderPost();
      renderComments();
      elements.commentsSection.style.display = "";
    } catch (error) {
      elements.card.innerHTML = `<p style="color:#d43a5e; font-size:13px;">${escapeHtml(error.message)}</p>`;
    }
  }

  function renderPost() {
    const post = state.post;
    const images = post.imageUrls.map(url => `<img src="${url}" alt="첨부 이미지" loading="lazy">`).join("");
    elements.card.innerHTML = `
      <span class="post-badge">${BOARD_LABELS[post.board] || "게시판"}</span>
      <h1 class="post-title" id="postTitleText">${escapeHtml(post.title)}</h1>
      <div class="post-meta">
        <span>${escapeHtml(post.authorDisplayName)}</span>
        <span>${formatDateTime(post.createdAt)}</span>
        <span>조회 ${post.viewCount}</span>
      </div>
      <div class="post-actions hidden" id="postActions">
        <button type="button" id="postEditToggle">수정</button>
        <button type="button" class="danger" id="postDeleteButton">삭제</button>
      </div>
      <form class="post-edit-form" id="postEditForm">
        <input type="text" id="postEditTitle" maxlength="100" required>
        <textarea id="postEditContent" maxlength="5000" required></textarea>
        <div class="post-edit-actions">
          <button type="submit" class="post-edit-save">저장</button>
          <button type="button" class="post-edit-cancel" id="postEditCancel">취소</button>
        </div>
        <p class="post-error hidden" id="postEditError"></p>
      </form>
      ${images ? `<div class="post-images">${images}</div>` : ""}
      <div class="post-content" id="postContentText">${escapeHtml(post.content)}</div>
    `;

    if (canManage(post.authorId)) {
      document.getElementById("postActions").classList.remove("hidden");
    }

    document.getElementById("postEditToggle").addEventListener("click", () => {
      document.getElementById("postEditTitle").value = post.title;
      document.getElementById("postEditContent").value = post.content;
      document.getElementById("postEditForm").classList.add("visible");
      document.getElementById("postContentText").classList.add("hidden");
    });

    document.getElementById("postEditCancel").addEventListener("click", () => {
      document.getElementById("postEditForm").classList.remove("visible");
      document.getElementById("postContentText").classList.remove("hidden");
    });

    document.getElementById("postEditForm").addEventListener("submit", async event => {
      event.preventDefault();
      const errorBox = document.getElementById("postEditError");
      errorBox.classList.add("hidden");
      const title = document.getElementById("postEditTitle").value;
      const content = document.getElementById("postEditContent").value;
      try {
        const response = await fetch(`/api/board/posts/${postId}`, {
          method: "PUT",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ title, content })
        });
        const data = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(data.error || "수정하지 못했습니다.");

        state.post.title = title;
        state.post.content = content;
        document.getElementById("postTitleText").textContent = title;
        document.getElementById("postContentText").textContent = content;
        document.getElementById("postEditForm").classList.remove("visible");
        document.getElementById("postContentText").classList.remove("hidden");
      } catch (error) {
        errorBox.textContent = error.message;
        errorBox.classList.remove("hidden");
      }
    });

    document.getElementById("postDeleteButton").addEventListener("click", async () => {
      if (!confirm("게시글을 삭제할까요? 삭제하면 되돌릴 수 없습니다.")) return;
      try {
        const response = await fetch(`/api/board/posts/${postId}`, { method: "DELETE" });
        const data = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(data.error || "삭제하지 못했습니다.");
        window.location.assign(`/board.html?board=${post.board}`);
      } catch (error) {
        alert(error.message);
      }
    });
  }

  function renderComments() {
    const comments = state.post.comments || [];
    elements.commentsHeading.textContent = `댓글 ${comments.length}`;
    elements.commentList.innerHTML = comments.length
      ? comments.map(comment => `
        <li class="comment-item" data-comment-id="${comment.id}">
          <div class="comment-head">
            <span class="comment-author">${escapeHtml(comment.authorDisplayName)}</span>
            <span class="comment-date">
              ${formatDateTime(comment.createdAt)}
              ${canManage(comment.authorId) ? `<button type="button" class="comment-delete" data-comment-id="${comment.id}">삭제</button>` : ""}
            </span>
          </div>
          <div class="comment-body">${escapeHtml(comment.content)}</div>
        </li>
      `).join("")
      : '<li class="comment-empty">아직 댓글이 없습니다.</li>';

    elements.commentList.querySelectorAll(".comment-delete").forEach(button => {
      button.addEventListener("click", () => deleteComment(button.dataset.commentId));
    });

    renderCommentForm();
  }

  function renderCommentForm() {
    if (state.currentUser) {
      elements.commentFormArea.innerHTML = `
        <form class="comment-form" id="commentForm">
          <textarea id="commentContent" maxlength="1000" required placeholder="댓글을 입력해 주세요"></textarea>
          <button type="submit">댓글 등록</button>
          <p class="post-error hidden" id="commentError"></p>
        </form>
      `;
      document.getElementById("commentForm").addEventListener("submit", async event => {
        event.preventDefault();
        const textarea = document.getElementById("commentContent");
        const errorBox = document.getElementById("commentError");
        errorBox.classList.add("hidden");
        try {
          const response = await fetch(`/api/board/posts/${postId}/comments`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ content: textarea.value })
          });
          const data = await response.json().catch(() => ({}));
          if (!response.ok) throw new Error(data.error || "댓글을 등록하지 못했습니다.");
          state.post.comments.push(data);
          textarea.value = "";
          renderComments();
        } catch (error) {
          errorBox.textContent = error.message;
          errorBox.classList.remove("hidden");
        }
      });
    } else {
      elements.commentFormArea.innerHTML = '<p class="comment-login-hint">댓글을 쓰려면 <button type="button" id="commentLoginPrompt">로그인</button>이 필요합니다.</p>';
      document.getElementById("commentLoginPrompt").addEventListener("click", () => document.getElementById("memberButton").click());
    }
  }

  async function deleteComment(commentId) {
    if (!confirm("댓글을 삭제할까요?")) return;
    try {
      const response = await fetch(`/api/board/comments/${commentId}`, { method: "DELETE" });
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.error || "삭제하지 못했습니다.");
      state.post.comments = state.post.comments.filter(comment => comment.id !== commentId);
      renderComments();
    } catch (error) {
      alert(error.message);
    }
  }

  window.addEventListener("board:auth-changed", event => {
    state.currentUser = event.detail;
    if (state.post) {
      renderPost();
      renderComments();
    }
  });
})();
