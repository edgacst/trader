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
    const tierLabel = currentUser.tierLabel || (currentUser.canWatchLive ? "프리미엄 회원" : "무료 회원");
    elements.accountTier.textContent = `${tierLabel} · ${currentUser.emailVerified ? "이메일 인증 완료" : "이메일 인증 필요"}`;
    elements.accountTier.classList.toggle("premium", Boolean(currentUser.canWatchLive));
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
  // 배경(바깥쪽)을 눌렀을 때 바로 닫히던 동작은 제거했다. 입력 중 실수로
  // 모달 바깥을 클릭/터치하거나, 일부 브라우저 확장(비밀번호 관리자 등)이
  // 배경 좌표로 합성 클릭을 보내는 경우 입력 중이던 내용이 날아가는 문제가
  // 있었다. 닫기는 X 버튼과 Esc 키로만 가능하다.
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
          privacyAccepted: document.getElementById("registerPrivacy").checked,
          referrerCode: document.getElementById("registerReferrerCode").value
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

// ---- 게시판 목록/글쓰기 ----
(() => {
  const PAGE_SIZE = 15;
  const state = { board: "profit", page: 1, totalCount: 0, currentUser: null };

  const elements = {
    tabs: document.querySelectorAll("[data-board]"),
    count: document.getElementById("boardCount"),
    writeArea: document.getElementById("boardWriteArea"),
    writeToggle: document.getElementById("boardWriteToggle"),
    writeForm: document.getElementById("boardWriteForm"),
    writeCancel: document.getElementById("boardWriteCancel"),
    writeError: document.getElementById("boardWriteError"),
    title: document.getElementById("boardWriteTitle"),
    content: document.getElementById("boardWriteContent"),
    images: document.getElementById("boardWriteImages"),
    list: document.getElementById("boardPostList"),
    pagination: document.getElementById("boardPagination")
  };

  const escapeHtml = value => String(value)
    .replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;").replaceAll("'", "&#39;");

  const formatDate = isoText => {
    const date = new Date(isoText);
    if (Number.isNaN(date.getTime())) return "";
    return `${date.getFullYear()}.${String(date.getMonth() + 1).padStart(2, "0")}.${String(date.getDate()).padStart(2, "0")}`;
  };

  const setWriteError = message => {
    elements.writeError.textContent = message || "";
    elements.writeError.classList.toggle("hidden", !message);
  };

  const showWriteButton = () => {
    if (!elements.writeArea) return;

    // 공지사항 게시판은 운영자만 글을 쓸 수 있다. 운영자가 아니면 글쓰기 영역을 아예 숨긴다.
    if (state.board === "notice" && !(state.currentUser && state.currentUser.isAdmin)) {
      elements.writeArea.innerHTML = '<span class="board-login-hint">공지사항은 운영자만 작성할 수 있습니다.</span>';
      elements.writeForm.classList.add("hidden");
      return;
    }

    if (state.currentUser) {
      elements.writeArea.innerHTML = '<button id="boardWriteToggle" class="board-write-toggle" type="button">글쓰기</button>';
      document.getElementById("boardWriteToggle").addEventListener("click", () => {
        elements.writeForm.classList.remove("hidden");
        elements.writeForm.scrollIntoView({ behavior: "smooth", block: "nearest" });
        elements.title.focus();
      });
    } else {
      elements.writeArea.innerHTML = '<span class="board-login-hint">글을 쓰려면 <button type="button" id="boardLoginPrompt">로그인</button>이 필요합니다.</span>';
      document.getElementById("boardLoginPrompt").addEventListener("click", () => document.getElementById("memberButton").click());
      elements.writeForm.classList.add("hidden");
    }
  };

  const loadPosts = async () => {
    elements.list.innerHTML = '<li class="board-empty">불러오는 중…</li>';
    try {
      const response = await fetch(`/api/board/posts?board=${state.board}&page=${state.page}&pageSize=${PAGE_SIZE}`);
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.error || "게시글을 불러오지 못했습니다.");

      state.totalCount = data.totalCount || 0;
      elements.count.textContent = `전체 ${state.totalCount}건`;

      if (!data.items || data.items.length === 0) {
        elements.list.innerHTML = '<li class="board-empty">아직 등록된 글이 없습니다.</li>';
        elements.pagination.innerHTML = "";
        return;
      }

      elements.list.innerHTML = data.items.map((post, index) => `
        <li>
          <a class="board-row" href="/board-post.html?id=${post.id}">
            <span class="board-row-number">${state.totalCount - ((state.page - 1) * PAGE_SIZE + index)}</span>
            <span class="board-row-title">
              ${post.hasImage ? '<span class="board-image-badge">📷</span>' : ""}
              ${escapeHtml(post.title)}
              ${post.commentCount > 0 ? `<span class="board-comment-badge">[${post.commentCount}]</span>` : ""}
            </span>
            <span class="board-row-meta">
              <span>${escapeHtml(post.authorDisplayName)}</span>
              <span>${formatDate(post.createdAt)}</span>
            </span>
          </a>
        </li>
      `).join("");

      renderPagination();
    } catch (error) {
      elements.list.innerHTML = `<li class="board-empty">${escapeHtml(error.message)}</li>`;
    }
  };

  const renderPagination = () => {
    const totalPages = Math.max(1, Math.ceil(state.totalCount / PAGE_SIZE));
    if (totalPages <= 1) {
      elements.pagination.innerHTML = "";
      return;
    }
    const buttons = [];
    buttons.push(`<button ${state.page <= 1 ? "disabled" : ""} data-page="${state.page - 1}">‹</button>`);
    for (let index = 1; index <= totalPages; index += 1) {
      buttons.push(`<button class="${index === state.page ? "active" : ""}" data-page="${index}">${index}</button>`);
    }
    buttons.push(`<button ${state.page >= totalPages ? "disabled" : ""} data-page="${state.page + 1}">›</button>`);
    elements.pagination.innerHTML = buttons.join("");
    elements.pagination.querySelectorAll("button[data-page]").forEach(button => {
      button.addEventListener("click", () => {
        state.page = Number(button.dataset.page);
        loadPosts();
      });
    });
  };

  elements.tabs.forEach(button => {
    button.addEventListener("click", () => {
      if (button.dataset.board === state.board) return;
      elements.tabs.forEach(tab => tab.classList.toggle("active", tab === button));
      state.board = button.dataset.board;
      state.page = 1;
      elements.writeForm.classList.add("hidden");
      setWriteError("");
      showWriteButton();
      loadPosts();
    });
  });

  elements.writeCancel.addEventListener("click", () => {
    elements.writeForm.classList.add("hidden");
    elements.writeForm.reset();
    setWriteError("");
  });

  elements.writeForm.addEventListener("submit", async event => {
    event.preventDefault();
    setWriteError("");

    if (elements.images.files.length > 5) {
      setWriteError("이미지는 최대 5장까지 첨부할 수 있습니다.");
      return;
    }

    const formData = new FormData();
    formData.append("board", state.board);
    formData.append("title", elements.title.value);
    formData.append("content", elements.content.value);
    Array.from(elements.images.files).forEach(file => formData.append("images", file));

    const submitButton = elements.writeForm.querySelector(".board-write-submit");
    submitButton.disabled = true;
    try {
      const response = await fetch("/api/board/posts", { method: "POST", body: formData });
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.error || "게시글을 등록하지 못했습니다.");

      elements.writeForm.reset();
      elements.writeForm.classList.add("hidden");
      state.page = 1;
      await loadPosts();
    } catch (error) {
      setWriteError(error.message);
    } finally {
      submitButton.disabled = false;
    }
  });

  window.addEventListener("board:auth-changed", event => {
    state.currentUser = event.detail;
    showWriteButton();
  });

  showWriteButton();
  loadPosts();
})();
