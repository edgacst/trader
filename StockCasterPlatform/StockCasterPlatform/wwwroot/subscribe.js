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
      window.dispatchEvent(new CustomEvent("subscribe:auth-changed", { detail: currentUser }));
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
      window.dispatchEvent(new CustomEvent("subscribe:auth-changed", { detail: currentUser }));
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
      window.dispatchEvent(new CustomEvent("subscribe:auth-changed", { detail: null }));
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
      window.dispatchEvent(new CustomEvent("subscribe:auth-changed", { detail: null }));
    } catch (error) { setError(error.message); }
  });

  // 추천 링크(예: /subscribe.html?ref=아이디)로 들어오면 추천인 아이디를 자동으로
  // 채워 둔다.
  const applyReferralCodeFromUrl = () => {
    const refCode = new URLSearchParams(window.location.search).get("ref");
    if (!refCode) return;
    const field = document.getElementById("registerReferrerCode");
    if (field) field.value = refCode;
    if (!currentUser) showModal("register");
  };

  window.addEventListener("load", async () => {
    try {
      const result = await request("/api/auth/me");
      currentUser = result.isAuthenticated ? result.user : null;
    } catch {
      currentUser = null;
    }
    renderAuth();
    applyReferralCodeFromUrl();
    window.dispatchEvent(new CustomEvent("subscribe:auth-changed", { detail: currentUser }));
  });

  window.subscribePageAuth = {
    getCurrentUser: () => currentUser,
    openLogin: () => showModal("login")
  };
})();

// ---- 정회원 신청(계좌이체) 플랜 카드 · 입금 신청 모달 ----
(() => {
  // 서버 SubscriptionPlans 카탈로그와 동일한 값. 화면 표시는 이 값을 쓰고,
  // 실제 제출 시에는 서버가 PlanKey로 금액/기간을 다시 조회해 확정한다.
  const PLAN_INFO = {
    Light: { label: "라이트회원", amountWon: 550000 },
    Blue: { label: "블루회원", amountWon: 1350000 },
    Diamond: { label: "다이아몬드회원", amountWon: 2310000 },
    Premium: { label: "프리미엄회원", amountWon: 5500000 }
  };

  const elements = {
    modal: document.getElementById("depositModal"),
    closeButton: document.getElementById("depositCloseButton"),
    body: document.getElementById("depositBody"),
    success: document.getElementById("depositSuccess"),
    title: document.getElementById("depositTitle"),
    desc: document.getElementById("depositDesc"),
    amount: document.getElementById("depositAmount"),
    error: document.getElementById("depositError"),
    submitButton: document.getElementById("depositSubmitButton")
  };

  let activePlanKey = null;

  const formatWon = amount => `${amount.toLocaleString("ko-KR")}원`;

  const setError = message => {
    elements.error.textContent = message || "";
    elements.error.classList.toggle("hidden", !message);
  };

  const openModal = planKey => {
    const plan = PLAN_INFO[planKey];
    if (!plan) return;
    activePlanKey = planKey;
    setError("");
    elements.body.classList.remove("hidden");
    elements.success.classList.add("hidden");
    elements.title.textContent = `계좌이체로 ${plan.label} 구독`;
    elements.desc.textContent = `${formatWon(plan.amountWon)} 입금 후, 아래 계좌로 입금해 주시면 확인 후 적용됩니다.`;
    elements.amount.textContent = formatWon(plan.amountWon);
    elements.submitButton.disabled = false;
    elements.submitButton.textContent = "입금 신청하기";
    elements.modal.classList.remove("hidden");
    elements.modal.setAttribute("aria-hidden", "false");
    document.body.classList.add("modal-open");
  };

  const closeModal = () => {
    elements.modal.classList.add("hidden");
    elements.modal.setAttribute("aria-hidden", "true");
    document.body.classList.remove("modal-open");
    activePlanKey = null;
  };

  document.querySelectorAll("[data-open-deposit]").forEach(button => {
    button.addEventListener("click", () => {
      const currentUser = window.subscribePageAuth?.getCurrentUser?.();
      if (!currentUser) {
        window.subscribePageAuth?.openLogin?.();
        return;
      }
      openModal(button.dataset.openDeposit);
    });
  });

  elements.closeButton.addEventListener("click", closeModal);
  elements.modal.addEventListener("click", event => { if (event.target === elements.modal) closeModal(); });
  document.addEventListener("keydown", event => { if (event.key === "Escape" && !elements.modal.classList.contains("hidden")) closeModal(); });

  elements.submitButton.addEventListener("click", async () => {
    if (!activePlanKey) return;
    setError("");
    elements.submitButton.disabled = true;
    elements.submitButton.textContent = "신청 처리 중…";
    try {
      const response = await fetch("/api/subscription/requests", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ planKey: activePlanKey })
      });
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.error || "신청을 접수하지 못했습니다.");

      elements.body.classList.add("hidden");
      elements.success.classList.remove("hidden");
    } catch (error) {
      setError(error.message);
      elements.submitButton.disabled = false;
      elements.submitButton.textContent = "입금 신청하기";
    }
  });
})();
