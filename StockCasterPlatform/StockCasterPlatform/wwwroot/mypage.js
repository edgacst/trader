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
      window.dispatchEvent(new CustomEvent("mypage:auth-changed", { detail: currentUser }));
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
      window.dispatchEvent(new CustomEvent("mypage:auth-changed", { detail: currentUser }));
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
      window.dispatchEvent(new CustomEvent("mypage:auth-changed", { detail: null }));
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
      window.dispatchEvent(new CustomEvent("mypage:auth-changed", { detail: null }));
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
    window.dispatchEvent(new CustomEvent("mypage:auth-changed", { detail: currentUser }));
  });
})();

// ---- 마이페이지 본문: 구독 현황 · 만료 D-day · 신청(입금) 이력 ----
(() => {
  const PLAN_LABELS = {
    Light: "라이트회원",
    Blue: "블루회원",
    Diamond: "다이아몬드회원",
    Premium: "프리미엄회원"
  };
  const STATUS_LABELS = {
    Pending: "확인 대기",
    Confirmed: "승인 완료",
    Rejected: "거절됨"
  };
  const PAYOUT_STATUS_LABELS = {
    Pending: "처리 대기",
    Completed: "지급 완료",
    Rejected: "거절됨"
  };

  const els = {
    loggedOut: document.getElementById("mypageLoggedOut"),
    content: document.getElementById("mypageContent"),
    historySection: document.getElementById("mypageHistorySection"),
    name: document.getElementById("mypageName"),
    username: document.getElementById("mypageUsername"),
    email: document.getElementById("mypageEmail"),
    joinedAt: document.getElementById("mypageJoinedAt"),
    tier: document.getElementById("mypageTier"),
    expiry: document.getElementById("mypageExpiry"),
    renewBanner: document.getElementById("mypageRenewBanner"),
    renewText: document.getElementById("mypageRenewText"),
    historyBody: document.getElementById("mypageHistoryBody"),
    historyEmpty: document.getElementById("mypageHistoryEmpty"),
    referralIneligibleNote: document.getElementById("referralIneligibleNote"),
    referralDetails: document.getElementById("referralDetails"),
    referralLinkInput: document.getElementById("referralLinkInput"),
    copyReferralLinkButton: document.getElementById("copyReferralLinkButton"),
    referralTotalEarned: document.getElementById("referralTotalEarned"),
    referralAvailable: document.getElementById("referralAvailable"),
    referralCount: document.getElementById("referralCount"),
    referralPayoutForm: document.getElementById("referralPayoutForm"),
    referralPayoutAmount: document.getElementById("referralPayoutAmount"),
    referralPayoutBank: document.getElementById("referralPayoutBank"),
    referralPayoutError: document.getElementById("referralPayoutError"),
    referralHistorySection: document.getElementById("mypageReferralHistorySection"),
    referralHistoryBody: document.getElementById("mypageReferralHistoryBody"),
    referralHistoryEmpty: document.getElementById("mypageReferralHistoryEmpty"),
    referredMembersSection: document.getElementById("mypageReferredMembersSection"),
    referredMembersBody: document.getElementById("mypageReferredMembersBody"),
    referredMembersEmpty: document.getElementById("mypageReferredMembersEmpty")
  };

  let referralAvailableWon = 0;

  const formatDate = value => {
    if (!value) return "-";
    const date = new Date(value);
    return `${date.getFullYear()}.${String(date.getMonth() + 1).padStart(2, "0")}.${String(date.getDate()).padStart(2, "0")}`;
  };

  const formatWon = amount => `${Number(amount).toLocaleString("ko-KR")}원`;

  const daysUntil = value => {
    if (!value) return null;
    const now = new Date();
    const target = new Date(value);
    const diffMs = target.setHours(0, 0, 0, 0) - now.setHours(0, 0, 0, 0);
    return Math.round(diffMs / 86400000);
  };

  const renderProfile = user => {
    els.name.textContent = user.displayName;
    els.username.textContent = `@${user.username}`;
    els.email.textContent = user.email || "-";
    els.joinedAt.textContent = `가입일 ${formatDate(user.createdAt)}`;
  };

  const renderMembership = user => {
    const planLabel = user.subscriptionPlan ? (PLAN_LABELS[user.subscriptionPlan] || user.subscriptionPlan) : null;
    els.tier.textContent = planLabel ? `${planLabel} (${user.tierLabel || "정회원"})` : (user.tierLabel || "무료 회원");

    els.renewBanner.classList.add("hidden");

    if (user.isPremiumActive && !user.premiumExpiresAt) {
      els.expiry.textContent = "만료 없이 계속 이용 가능합니다.";
      return;
    }

    if (user.isPremiumActive && user.premiumExpiresAt) {
      const dday = daysUntil(user.premiumExpiresAt);
      els.expiry.textContent = `이용 만료일: ${formatDate(user.premiumExpiresAt)} (D-${dday})`;
      if (dday !== null && dday <= 7) {
        els.renewText.textContent = dday >= 0
          ? `구독 만료가 ${dday}일 남았어요. 끊김 없이 이용하시려면 미리 재구독해 주세요.`
          : "구독이 만료되었습니다. 재구독하시면 바로 다시 이용하실 수 있어요.";
        els.renewBanner.classList.remove("hidden");
      }
      return;
    }

    if (user.isTrialActive && user.trialEndsAt) {
      const dday = daysUntil(user.trialEndsAt);
      els.expiry.textContent = `무료체험 종료일: ${formatDate(user.trialEndsAt)} (D-${dday})`;
      els.renewText.textContent = "무료체험 기간입니다. 계속 이용하시려면 정회원 신청을 해주세요.";
      els.renewBanner.classList.remove("hidden");
      return;
    }

    els.expiry.textContent = "현재 이용 중인 유료 구독이 없습니다.";
    els.renewText.textContent = "정회원 등급으로 라이브 방송을 제한 없이 이용해 보세요.";
    els.renewBanner.classList.remove("hidden");
  };

  const renderHistory = requests => {
    els.historyBody.innerHTML = "";
    if (!requests.length) {
      els.historyEmpty.classList.remove("hidden");
      return;
    }
    els.historyEmpty.classList.add("hidden");
    requests
      .slice()
      .sort((a, b) => new Date(b.requestedAt) - new Date(a.requestedAt))
      .forEach(item => {
        const row = document.createElement("tr");
        const statusLabel = STATUS_LABELS[item.status] || item.status;
        row.innerHTML = `
          <td>${formatDate(item.requestedAt)}</td>
          <td>${item.planLabel}</td>
          <td>${formatWon(item.amountWon)}</td>
          <td><span class="mypage-status mypage-status-${item.status.toLowerCase()}">${statusLabel}</span></td>
          <td>${formatDate(item.decidedAt)}</td>
        `;
        els.historyBody.appendChild(row);
      });
  };

  const loadHistory = async () => {
    try {
      const response = await fetch("/api/subscription/requests/mine");
      if (!response.ok) return;
      const requests = await response.json();
      renderHistory(requests || []);
    } catch {
      // 이력 조회 실패 시 조용히 무시 — 구독 현황 표시에는 영향 없음
    }
  };

  const renderReferralHistory = payouts => {
    els.referralHistoryBody.innerHTML = "";
    if (!payouts.length) {
      els.referralHistoryEmpty.classList.remove("hidden");
      return;
    }
    els.referralHistoryEmpty.classList.add("hidden");
    payouts
      .slice()
      .sort((a, b) => new Date(b.requestedAt) - new Date(a.requestedAt))
      .forEach(item => {
        const row = document.createElement("tr");
        const statusLabel = PAYOUT_STATUS_LABELS[item.status] || item.status;
        row.innerHTML = `
          <td>${formatDate(item.requestedAt)}</td>
          <td>${formatWon(item.amountWon)}</td>
          <td><span class="mypage-status mypage-status-${item.status.toLowerCase()}">${statusLabel}</span></td>
          <td>${formatDate(item.decidedAt)}</td>
        `;
        els.referralHistoryBody.appendChild(row);
      });
  };

  // 결제(적립) 여부와 상관없이, 내 추천 코드로 가입한 회원을 전부 보여준다.
  // (적립 횟수 기준 "추천 가입자" 숫자와는 다를 수 있다 — 가입만 하고 아직
  // 결제 승인 전인 회원도 여기엔 포함된다.)
  const renderReferredMembers = referredMembers => {
    els.referredMembersBody.innerHTML = "";
    if (!referredMembers.length) {
      els.referredMembersEmpty.classList.remove("hidden");
      return;
    }
    els.referredMembersEmpty.classList.add("hidden");
    referredMembers.forEach(item => {
      const row = document.createElement("tr");
      row.innerHTML = `
        <td>${item.displayName}</td>
        <td>@${item.username}</td>
        <td>${item.tierLabel}</td>
        <td>${formatDate(item.createdAt)}</td>
      `;
      els.referredMembersBody.appendChild(row);
    });
  };

  // 추천 적립금은 프리미엄(파트너회원) 전용 혜택이다. 프리미엄이 아니면 안내
  // 문구만 보여주고, 링크·적립금·출금 UI는 숨긴다.
  const renderReferral = async user => {
    els.referralIneligibleNote.classList.toggle("hidden", Boolean(user.isPremiumActive));
    els.referralDetails.classList.toggle("hidden", !user.isPremiumActive);
    els.referralHistorySection.classList.toggle("hidden", !user.isPremiumActive);
    els.referredMembersSection.classList.toggle("hidden", !user.isPremiumActive);
    if (!user.isPremiumActive) return;

    try {
      const [summary, payouts, referredMembers] = await Promise.all([
        fetch("/api/referral/summary").then(response => response.ok ? response.json() : null),
        fetch("/api/referral/payouts/mine").then(response => response.ok ? response.json() : []),
        fetch("/api/referral/referred-members").then(response => response.ok ? response.json() : [])
      ]);
      if (summary) {
        els.referralLinkInput.value = `${window.location.origin}/?ref=${encodeURIComponent(summary.referralCode)}`;
        els.referralTotalEarned.textContent = formatWon(summary.totalEarnedWon);
        els.referralAvailable.textContent = formatWon(summary.availableWon);
        referralAvailableWon = summary.availableWon;
      }
      renderReferralHistory(payouts || []);
      renderReferredMembers(referredMembers || []);
      els.referralCount.textContent = `${(referredMembers || []).length}명`;
    } catch {
      // 추천 적립금 조회 실패 시 조용히 무시 — 나머지 마이페이지 표시에는 영향 없음
    }
  };

  const render = user => {
    els.loggedOut.classList.toggle("hidden", Boolean(user));
    els.content.classList.toggle("hidden", !user);
    els.historySection.classList.toggle("hidden", !user);
    if (!user) return;
    renderProfile(user);
    renderMembership(user);
    loadHistory();
    renderReferral(user);
  };

  els.copyReferralLinkButton.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(els.referralLinkInput.value);
      els.copyReferralLinkButton.textContent = "복사됨";
      setTimeout(() => { els.copyReferralLinkButton.textContent = "복사"; }, 1500);
    } catch {
      els.referralLinkInput.select();
    }
  });

  els.referralPayoutForm.addEventListener("submit", async event => {
    event.preventDefault();
    els.referralPayoutError.classList.add("hidden");
    const amountWon = Number(els.referralPayoutAmount.value);
    if (!amountWon || amountWon <= 0) {
      els.referralPayoutError.textContent = "출금 신청 금액을 올바르게 입력해 주세요.";
      els.referralPayoutError.classList.remove("hidden");
      return;
    }
    if (amountWon > referralAvailableWon) {
      els.referralPayoutError.textContent = `출금 가능 금액(${formatWon(referralAvailableWon)})을 초과했습니다.`;
      els.referralPayoutError.classList.remove("hidden");
      return;
    }
    try {
      const response = await fetch("/api/referral/payouts", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ amountWon, bankInfo: els.referralPayoutBank.value || null })
      });
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.error || "출금 신청에 실패했습니다.");
      els.referralPayoutForm.reset();
      alert("출금을 신청했습니다. 운영자 확인 후 지급됩니다.");
      const meResult = await fetch("/api/auth/me").then(response => response.json()).catch(() => null);
      if (meResult?.isAuthenticated) renderReferral(meResult.user);
    } catch (error) {
      els.referralPayoutError.textContent = error.message;
      els.referralPayoutError.classList.remove("hidden");
    }
  });

  window.addEventListener("mypage:auth-changed", event => render(event.detail));
})();
