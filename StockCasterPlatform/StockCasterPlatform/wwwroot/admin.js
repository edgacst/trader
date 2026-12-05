(() => {
  const loginCard = document.getElementById("adminLoginCard");
  const dashboard = document.getElementById("adminDashboard");
  const loginError = document.getElementById("adminLoginError");
  const toast = document.getElementById("adminToast");
  let currentUser = null;
  let refreshTimer = null;
  let chatPolicyDirty = false;
  const MEMBERS_PER_PAGE = 10;
  let allMembers = [];
  let memberPage = 1;

  // 채팅 메시지 관리 목록에서도 회원용 채팅창과 동일한 플랜 배지를 보여준다.
  const PLAN_BADGES = {
    Light: { label: "라이트", className: "light" },
    Blue: { label: "블루", className: "blue" },
    Diamond: { label: "다이아몬드", className: "diamond" },
    Premium: { label: "프리미엄", className: "premium" }
  };

  const request = async (url, options = {}) => {
    const response = await fetch(url, {
      cache: "no-store",
      ...options,
      headers: { "Content-Type": "application/json", ...(options.headers || {}) }
    });
    const data = await response.json().catch(() => ({}));
    if (!response.ok) {
      const error = new Error(data.error || (response.status === 403 ? "운영자 권한이 필요합니다." : "요청을 처리하지 못했습니다."));
      error.status = response.status;
      throw error;
    }
    return data;
  };

  const showToast = message => {
    toast.textContent = message;
    toast.classList.add("visible");
    clearTimeout(showToast.timer);
    showToast.timer = setTimeout(() => toast.classList.remove("visible"), 1800);
  };

  const showLogin = message => {
    currentUser = null;
    loginCard.classList.remove("hidden");
    dashboard.classList.add("hidden");
    loginError.textContent = message || "";
    loginError.classList.toggle("hidden", !message);
    clearInterval(refreshTimer);
  };

  const showDashboard = user => {
    currentUser = user;
    document.getElementById("adminIdentity").textContent = `${user.displayName} 님 · ${user.roleLabel || "관리자"}`;
    loginCard.classList.add("hidden");
    dashboard.classList.remove("hidden");
    document.querySelectorAll(".admin-admin-only").forEach(element =>
      element.classList.toggle("hidden", user.role !== "Admin"));
    clearInterval(refreshTimer);
    refreshTimer = setInterval(loadDashboard, 4000);
  };

  const formatDate = value => new Intl.DateTimeFormat("ko-KR", {
    month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false
  }).format(new Date(value));

  // 색상 피커(input[type=color])를 클릭하는 순간 contenteditable의 포커스가 빠져나가면서
  // 브라우저가 선택 영역(드래그해 둔 텍스트)을 지워버린다. 그래서 execCommand 계열은
  // "선택했던 부분에 색을 입힌다"는 동작이 실제로는 잘 안 먹는 경우가 많았다.
  // 포커스가 빠지기 직전(mousedown)에 선택 영역을 저장해 뒀다가, 색/크기를 고른 뒤
  // 그 저장된 영역을 복원해서 적용하는 방식으로 바꾼다.
  const createSelectionTracker = editor => {
    let savedRange = null;
    const capture = () => {
      const selection = window.getSelection();
      if (selection && selection.rangeCount > 0 && editor.contains(selection.anchorNode) && editor.contains(selection.focusNode)) {
        savedRange = selection.getRangeAt(0).cloneRange();
      }
    };
    editor.addEventListener("mouseup", capture);
    editor.addEventListener("keyup", capture);
    return {
      capture,
      // 저장해 둔 선택 영역을 다시 선택 상태로 만들고 그 Range를 돌려준다.
      // 저장된 게 없거나 커서만 있던 상태였으면(선택한 글자가 없으면) 전체 내용을 대상으로 한다.
      restore: () => {
        editor.focus();
        const selection = window.getSelection();
        selection.removeAllRanges();
        if (savedRange && !savedRange.collapsed) {
          selection.addRange(savedRange);
          return selection.getRangeAt(0);
        }
        const range = document.createRange();
        range.selectNodeContents(editor);
        selection.addRange(range);
        return range;
      }
    };
  };

  // 주어진 Range를 span으로 감싸 색상·글자 크기를 적용한다. execCommand를 쓰지 않는
  // 방식이라 브라우저마다 동작이 달라지는 문제 없이 동일하게 동작한다.
  const wrapRangeWithStyle = (range, { color, size } = {}) => {
    if (!range || range.collapsed) return;
    const span = document.createElement("span");
    if (color) span.style.color = color;
    if (size) span.style.fontSize = size;
    try {
      range.surroundContents(span);
    } catch {
      // 선택 영역이 여러 엘리먼트에 걸쳐 있으면 surroundContents가 실패할 수 있어
      // 내용을 통째로 꺼내 span으로 감싼 뒤 다시 넣는다.
      const contents = range.extractContents();
      span.appendChild(contents);
      range.insertNode(span);
    }
    const selection = window.getSelection();
    const newRange = document.createRange();
    newRange.selectNodeContents(span);
    selection.removeAllRanges();
    selection.addRange(newRange);
  };

  // 제목처럼 한 줄만 입력받는 서식 입력창에서는 Enter로 줄바꿈이 생기거나
  // 붙여넣기로 줄바꿈이 섞여 들어가지 않도록 막는다.
  const enforceSingleLine = editor => {
    editor.addEventListener("keydown", event => {
      if (event.key === "Enter") event.preventDefault();
    });
    editor.addEventListener("paste", event => {
      event.preventDefault();
      const text = (event.clipboardData || window.clipboardData).getData("text/plain").replace(/[\r\n]+/g, " ");
      const selection = window.getSelection();
      if (!selection || selection.rangeCount === 0) return;
      const range = selection.getRangeAt(0);
      range.deleteContents();
      const node = document.createTextNode(text);
      range.insertNode(node);
      range.setStartAfter(node);
      range.setEndAfter(node);
      selection.removeAllRanges();
      selection.addRange(range);
    });
  };

  // HTML 서식 문자열에서 태그만 걷어낸 순수 텍스트를 돌려준다. 삭제 확인창이나
  // aria-label처럼 서식이 아니라 글자만 필요한 곳에 쓴다.
  const stripTags = html => {
    const template = document.createElement("template");
    template.innerHTML = html || "";
    return (template.content.textContent || "").trim();
  };

  // 업로드 폼처럼 정적으로 존재하는 서식 입력창에 툴바(색상/크기)를 연결한다.
  const wireRichTextToolbar = (editorId, colorId, sizeId, { singleLine = false } = {}) => {
    const editor = document.getElementById(editorId);
    const colorInput = document.getElementById(colorId);
    const sizeSelect = document.getElementById(sizeId);
    if (!editor || !colorInput || !sizeSelect) return;
    if (singleLine) enforceSingleLine(editor);
    const tracker = createSelectionTracker(editor);
    colorInput.addEventListener("mousedown", tracker.capture);
    sizeSelect.addEventListener("mousedown", tracker.capture);
    colorInput.addEventListener("change", () => wrapRangeWithStyle(tracker.restore(), { color: colorInput.value }));
    sizeSelect.addEventListener("change", () => wrapRangeWithStyle(tracker.restore(), { size: sizeSelect.value }));
  };

  // 교육 영상 목록처럼 동적으로 생성되는 행에서 쓸 서식 입력창(툴바 + contenteditable)을 만든다.
  const createRichTextField = (value, placeholder, { singleLine = false } = {}) => {
    const wrap = document.createElement("div");
    wrap.className = "rich-text-field";

    const toolbar = document.createElement("div");
    toolbar.className = "rich-text-toolbar";
    const colorInput = document.createElement("input");
    colorInput.type = "color";
    colorInput.className = "rt-color";
    colorInput.title = "글자 색상";
    colorInput.value = "#1a1a1a";
    const sizeSelect = document.createElement("select");
    sizeSelect.className = "rt-size";
    sizeSelect.title = "글자 크기";
    [["14px", "작게"], ["16px", "보통"], ["20px", "크게"], ["26px", "아주 크게"]].forEach(([optValue, label]) => {
      const option = document.createElement("option");
      option.value = optValue;
      option.textContent = label;
      if (optValue === "16px") option.selected = true;
      sizeSelect.append(option);
    });
    toolbar.append(colorInput, sizeSelect);

    const editor = document.createElement("div");
    editor.className = singleLine ? "rich-text-editor rich-text-editor-singleline" : "rich-text-editor";
    editor.contentEditable = "true";
    if (placeholder) editor.dataset.placeholder = placeholder;
    editor.innerHTML = value || "";
    if (singleLine) enforceSingleLine(editor);

    const tracker = createSelectionTracker(editor);
    colorInput.addEventListener("mousedown", tracker.capture);
    sizeSelect.addEventListener("mousedown", tracker.capture);
    colorInput.addEventListener("change", () => wrapRangeWithStyle(tracker.restore(), { color: colorInput.value }));
    sizeSelect.addEventListener("change", () => wrapRangeWithStyle(tracker.restore(), { size: sizeSelect.value }));

    wrap.append(toolbar, editor);
    return { wrap, editor };
  };

  const buildMemberRow = member => {
    const item = document.createElement("article");
    item.className = "member-row";
    const avatar = document.createElement("div");
    avatar.className = "member-avatar";
    avatar.textContent = member.displayName.slice(0, 2).toUpperCase();
    const copy = document.createElement("div");
    copy.className = "member-copy";
    const title = document.createElement("strong");
    title.textContent = member.displayName;
    if (member.roleLabel) {
      const adminBadge = document.createElement("i");
      adminBadge.textContent = member.roleLabel;
      title.append(" ", adminBadge);
    }
    const details = document.createElement("span");
    details.textContent = `@${member.username} · ${member.roleLabel || "일반 회원"} · ${member.tierLabel}${member.phoneNumber ? ` · 연락처 ${member.phoneNumber}` : ""} · ${formatDate(member.createdAt)} 가입`;
    if (member.subscriptionPlan && member.premiumExpiresAt) {
      details.textContent += ` · ${member.subscriptionPlan} 구독 (${formatDate(member.premiumExpiresAt)}까지)`;
    }
    if (member.isMuted) {
      const restriction = member.mutedUntil ? `${formatDate(member.mutedUntil)}까지 채팅 제한` : "채팅 영구 제한";
      details.textContent += ` · ${restriction}`;
    }
    copy.append(title, details);
    item.append(avatar, copy);

    if (!member.isAdmin) {
      const actions = document.createElement("div");
      actions.className = "member-actions";

      const tier = document.createElement("select");
      tier.className = "tier-select";
      tier.setAttribute("aria-label", `${member.displayName} 회원 등급`);
      [{ value: "Free", label: "무료" }, { value: "Premium", label: "프리미엄" }].forEach(optionData => {
        const option = document.createElement("option");
        option.value = optionData.value;
        option.textContent = optionData.label;
        option.selected = member.tier === optionData.value;
        tier.append(option);
      });
      tier.addEventListener("change", () => setMemberTier(member, tier.value));

      const role = document.createElement("select");
      role.className = "role-select";
      role.setAttribute("aria-label", `${member.displayName} 권한`);
      [{ value: "Member", label: "일반 회원" }, { value: "Broadcaster", label: "방송 진행자" }, { value: "ChatModerator", label: "채팅 관리자" }].forEach(optionData => {
        const option = document.createElement("option");
        option.value = optionData.value;
        option.textContent = optionData.label;
        option.selected = member.role === optionData.value;
        role.append(option);
      });
      role.addEventListener("change", () => setMemberRole(member, role.value));

      const muteDuration = document.createElement("select");
      muteDuration.className = "mute-duration-select";
      muteDuration.setAttribute("aria-label", `${member.displayName} 채팅 제한 시간`);
      [
        { value: "10", label: "10분 제한" },
        { value: "60", label: "1시간 제한" },
        { value: "1440", label: "24시간 제한" },
        { value: "", label: "영구 제한" }
      ].forEach(optionData => {
        const option = document.createElement("option");
        option.value = optionData.value;
        option.textContent = optionData.label;
        muteDuration.append(option);
      });
      muteDuration.disabled = member.isMuted;

      const muteButton = document.createElement("button");
      muteButton.className = `moderation-button${member.isMuted ? " muted" : ""}`;
      muteButton.textContent = member.isMuted ? "제한 해제" : "채팅 제한";
      muteButton.addEventListener("click", () => setMuted(
        member,
        !member.isMuted,
        muteDuration.value ? Number(muteDuration.value) : null));

      const deleteButton = document.createElement("button");
      deleteButton.className = "member-delete-button";
      deleteButton.textContent = "회원 삭제";
      deleteButton.addEventListener("click", () => deleteMember(member));

      actions.append(tier, role, muteDuration, muteButton, deleteButton);
      item.append(actions);
    }
    return item;
  };

  // 회원 수가 많아지면 한 번에 다 그리면 스크롤이 너무 길어지므로, 10명씩 페이지로 나눠서 보여준다.
  // 등급/권한 변경이나 채팅 제한 같은 조치를 취하면 전체 목록을 다시 불러오는데(loadDashboard),
  // 그때마다 1페이지로 튕기면 여러 명을 연달아 관리하기 불편해서 현재 페이지 번호를 유지한다.
  const renderMemberPagination = totalPages => {
    let bar = document.getElementById("memberPagination");
    if (!bar) {
      bar = document.createElement("div");
      bar.id = "memberPagination";
      bar.className = "member-pagination";
      document.getElementById("memberList").insertAdjacentElement("afterend", bar);
    }
    bar.replaceChildren();
    if (totalPages <= 1) return;

    const prevButton = document.createElement("button");
    prevButton.type = "button";
    prevButton.className = "small-refresh";
    prevButton.textContent = "이전";
    prevButton.disabled = memberPage <= 1;
    prevButton.addEventListener("click", () => { memberPage -= 1; renderMemberPage(); });

    const label = document.createElement("span");
    label.textContent = `${memberPage} / ${totalPages} 페이지 · 총 ${allMembers.length}명`;

    const nextButton = document.createElement("button");
    nextButton.type = "button";
    nextButton.className = "small-refresh";
    nextButton.textContent = "다음";
    nextButton.disabled = memberPage >= totalPages;
    nextButton.addEventListener("click", () => { memberPage += 1; renderMemberPage(); });

    bar.append(prevButton, label, nextButton);
  };

  const renderMemberPage = () => {
    const container = document.getElementById("memberList");
    container.replaceChildren();
    if (!allMembers.length) {
      container.innerHTML = '<div class="admin-empty">가입한 회원이 없습니다.</div>';
      renderMemberPagination(0);
      return;
    }

    const totalPages = Math.max(1, Math.ceil(allMembers.length / MEMBERS_PER_PAGE));
    memberPage = Math.min(Math.max(1, memberPage), totalPages);
    const start = (memberPage - 1) * MEMBERS_PER_PAGE;
    allMembers.slice(start, start + MEMBERS_PER_PAGE).forEach(member => container.append(buildMemberRow(member)));
    renderMemberPagination(totalPages);
  };

  const renderMembers = members => {
    allMembers = members;
    renderMemberPage();
  };

  const renderMessages = messages => {
    const container = document.getElementById("adminMessageList");
    container.replaceChildren();
    if (!messages.length) {
      container.innerHTML = '<div class="admin-empty">아직 채팅 메시지가 없습니다.</div>';
      return;
    }

    [...messages].reverse().forEach(message => {
      const item = document.createElement("article");
      item.className = "admin-message-row";
      const content = document.createElement("div");
      const meta = document.createElement("div");
      meta.className = "admin-message-meta";
      const planBadge = PLAN_BADGES[message.planBadge];
      if (planBadge) {
        const badge = document.createElement("span");
        badge.className = `chat-plan-badge ${planBadge.className}`;
        badge.textContent = planBadge.label;
        meta.append(badge);
      }
      const name = document.createElement("strong");
      name.textContent = message.displayName;
      const time = document.createElement("time");
      time.textContent = formatDate(message.sentAt);
      meta.append(name, time);
      const text = document.createElement("p");
      text.textContent = message.text;
      content.append(meta, text);
      const remove = document.createElement("button");
      remove.className = "delete-message-button";
      remove.type = "button";
      remove.textContent = "삭제";
      remove.addEventListener("click", () => deleteMessage(message.id));
      item.append(content, remove);
      container.append(item);
    });
  };

  const renderEducationVideos = videos => {
    const container = document.getElementById("adminEducationList");

    // 4초마다 자동 새로고침되는데, 그 사이에 관리자가 제목/설명을 수정 중이면
    // 목록을 다시 그려서 입력하던 내용(지우던 글자 포함)이 되돌아가 버리는 문제가 있었다.
    // 이 목록 안에 포커스가 있는 동안에는 다시 그리지 않고 그대로 둔다.
    if (container.contains(document.activeElement)) return;

    container.replaceChildren();
    if (!videos.length) {
      container.innerHTML = '<div class="admin-empty">아직 업로드된 교육 영상이 없습니다.</div>';
      return;
    }

    videos.forEach(video => {
      const row = document.createElement("article");
      row.className = "admin-replay-row";
      const image = document.createElement("img");
      image.src = video.thumbnailUrl;
      image.alt = "";

      const fields = document.createElement("div");
      fields.className = "admin-replay-fields";
      const titlePlainText = stripTags(video.title);
      const { wrap: titleField, editor: title } = createRichTextField(video.title, "제목", { singleLine: true });
      title.setAttribute("aria-label", `${titlePlainText} 제목`);
      const { wrap: descriptionField, editor: description } = createRichTextField(video.description || "", "설명 (선택)");
      description.setAttribute("aria-label", `${titlePlainText} 설명`);
      const meta = document.createElement("span");
      meta.textContent = `${formatDate(video.uploadedAt)} · ${formatFileSize(video.fileSizeBytes)} · 조회 ${(video.viewCount || 0).toLocaleString("ko-KR")}`;
      fields.append(titleField, descriptionField, meta);

      const actions = document.createElement("div");
      actions.className = "admin-replay-actions";
      const publishLabel = document.createElement("label");
      publishLabel.className = "publish-toggle";
      const published = document.createElement("input");
      published.type = "checkbox";
      published.checked = video.isPublished;
      publishLabel.append(published, document.createTextNode("회원 공개"));
      const save = document.createElement("button");
      save.className = "replay-save-button";
      save.type = "button";
      save.textContent = "저장";
      save.addEventListener("click", () => saveEducationVideo(video.id, title.innerHTML, description.innerHTML, published.checked));
      const remove = document.createElement("button");
      remove.className = "delete-message-button";
      remove.type = "button";
      remove.textContent = "삭제";
      remove.addEventListener("click", () => deleteEducationVideo(video.id, titlePlainText));
      actions.append(publishLabel, save, remove);
      row.append(image, fields, actions);
      container.append(row);
    });
  };

  const formatFileSize = bytes => {
    if (!bytes) return "0MB";
    const mb = bytes / (1024 * 1024);
    return mb >= 1024 ? `${(mb / 1024).toFixed(1)}GB` : `${mb.toFixed(1)}MB`;
  };


  const renderTickerMessages = messages => {
    const container = document.getElementById("tickerMessageList");
    container.replaceChildren();
    document.getElementById("tickerMessageCount").textContent = `${messages.length} / 20개`;
    if (!messages.length) {
      container.innerHTML = '<div class="admin-empty">등록된 스크롤 공지가 없습니다.</div>';
      return;
    }

    messages.forEach(message => {
      const item = document.createElement("article");
      item.className = "ticker-admin-item";
      const copy = document.createElement("div");
      const text = document.createElement("p");
      text.textContent = message.text;
      const time = document.createElement("time");
      time.textContent = `${formatDate(message.createdAt)} 등록`;
      copy.append(text, time);
      const remove = document.createElement("button");
      remove.className = "delete-message-button";
      remove.type = "button";
      remove.textContent = "삭제";
      remove.addEventListener("click", () => deleteTickerMessage(message));
      item.append(copy, remove);
      container.append(item);
    });
  };

  const renderReports = reports => {
    const container = document.getElementById("reportList");
    container.replaceChildren();
    document.getElementById("reportCount").textContent = `${reports.filter(report => report.status === "Open").length}건 처리 대기`;
    if (!reports.length) {
      container.innerHTML = '<div class="admin-empty">접수된 신고가 없습니다.</div>';
      return;
    }
    reports.forEach(report => {
      const row = document.createElement("article");
      row.className = `moderation-row ${report.status.toLowerCase()}`;
      const copy = document.createElement("div");
      const title = document.createElement("strong");
      title.textContent = `${report.category} · ${report.status === "Open" ? "처리 대기" : report.status === "Resolved" ? "처리 완료" : "기각"}`;
      const details = document.createElement("p");
      details.textContent = `${report.reporterName} 신고 · ${report.targetMemberName || "대상 미상"}${report.details ? ` · ${report.details}` : ""}`;
      const time = document.createElement("time");
      time.textContent = formatDate(report.createdAt);
      copy.append(title, details, time);
      const action = document.createElement("button");
      action.className = "moderation-button";
      action.textContent = report.status === "Open" ? "처리 완료" : "다시 열기";
      action.addEventListener("click", async () => {
        await request(`/api/admin/reports/${report.id}`, { method: "PUT", body: JSON.stringify({ status: report.status === "Open" ? "Resolved" : "Open" }) });
        showToast("신고 상태를 변경했습니다.");
        await loadDashboard();
      });
      row.append(copy, action);
      container.append(row);
    });
  };

  // 정회원 구독(계좌이체) 신청 내역: 대기 중인 건을 먼저 보여주고, 승인하면
  // MemberStore.GrantSubscriptionAsync가 서버에서 자동으로 호출되어 등급이
  // 부여된다. 거절은 신청만 종료하고 등급에는 영향을 주지 않는다.
  const renderSubscriptionRequests = requests => {
    const container = document.getElementById("subscriptionRequestList");
    container.replaceChildren();
    const pendingCount = requests.filter(item => item.status === "Pending").length;
    document.getElementById("subscriptionRequestCount").textContent = `${pendingCount}건 처리 대기`;
    if (!requests.length) {
      container.innerHTML = '<div class="admin-empty">구독 신청 내역이 없습니다.</div>';
      return;
    }
    requests.forEach(item => {
      const row = document.createElement("article");
      const statusLabel = item.status === "Pending" ? "확인 대기" : item.status === "Confirmed" ? "승인 완료" : "거절됨";
      row.className = `moderation-row ${item.status.toLowerCase()}`;
      const copy = document.createElement("div");
      const title = document.createElement("strong");
      title.textContent = `${item.memberDisplayName} (@${item.memberUsername}) · ${item.planLabel}`;
      const details = document.createElement("p");
      details.textContent = `${item.amountWon.toLocaleString("ko-KR")}원 · ${item.durationMonths}개월 · ${statusLabel}`;
      const time = document.createElement("time");
      time.textContent = `신청 ${formatDate(item.requestedAt)}${item.decidedAt ? ` · 처리 ${formatDate(item.decidedAt)}` : ""}`;
      copy.append(title, details, time);
      row.append(copy);

      if (item.status === "Pending") {
        const actions = document.createElement("div");
        actions.className = "moderation-actions";
        const confirmButton = document.createElement("button");
        confirmButton.className = "moderation-button confirm";
        confirmButton.textContent = "입금 확인·승인";
        confirmButton.addEventListener("click", async () => {
          if (!confirm(`${item.memberDisplayName}님의 ${item.planLabel} 입금을 확인하고 정회원으로 승인할까요?`)) return;
          try {
            await request(`/api/admin/subscription-requests/${item.id}/confirm`, { method: "POST", body: "{}" });
            showToast("구독을 승인하고 정회원 등급을 부여했습니다.");
            await loadDashboard();
          } catch (error) { showToast(error.message); }
        });
        const rejectButton = document.createElement("button");
        rejectButton.className = "moderation-button danger";
        rejectButton.textContent = "거절";
        rejectButton.addEventListener("click", async () => {
          if (!confirm(`${item.memberDisplayName}님의 신청을 거절할까요?`)) return;
          try {
            await request(`/api/admin/subscription-requests/${item.id}/reject`, { method: "POST", body: "{}" });
            showToast("신청을 거절했습니다.");
            await loadDashboard();
          } catch (error) { showToast(error.message); }
        });
        actions.append(confirmButton, rejectButton);
        row.append(actions);
      }

      container.append(row);
    });
  };

  // 추천인 적립금 출금 신청: 파트너회원이 마이페이지에서 신청하면 여기 대기 목록에
  // 올라온다. "지급 완료"를 누르면 해당 금액만큼 그 회원의 가용 적립금에서 빠지고
  // (ReferralStore가 Completed 상태를 가용 금액 계산에서 이미 차감 처리), 거절하면
  // 적립금은 그대로 남아 다시 출금 신청할 수 있다.
  const renderReferralPayouts = payouts => {
    const container = document.getElementById("referralPayoutList");
    container.replaceChildren();
    const pendingCount = payouts.filter(item => item.status === "Pending").length;
    document.getElementById("referralPayoutCount").textContent = `${pendingCount}건 처리 대기`;
    if (!payouts.length) {
      container.innerHTML = '<div class="admin-empty">출금 신청 내역이 없습니다.</div>';
      return;
    }
    payouts.forEach(item => {
      const row = document.createElement("article");
      const statusLabel = item.status === "Pending" ? "처리 대기" : item.status === "Completed" ? "지급 완료" : "거절됨";
      row.className = `moderation-row ${item.status.toLowerCase()}`;
      const copy = document.createElement("div");
      const title = document.createElement("strong");
      title.textContent = `${item.memberDisplayName} (@${item.memberUsername})`;
      const details = document.createElement("p");
      details.textContent = `${item.amountWon.toLocaleString("ko-KR")}원 · ${statusLabel}${item.bankInfo ? ` · ${item.bankInfo}` : ""}`;
      const time = document.createElement("time");
      time.textContent = `신청 ${formatDate(item.requestedAt)}${item.decidedAt ? ` · 처리 ${formatDate(item.decidedAt)}` : ""}`;
      copy.append(title, details, time);
      row.append(copy);

      if (item.status === "Pending") {
        const actions = document.createElement("div");
        actions.className = "moderation-actions";
        const confirmButton = document.createElement("button");
        confirmButton.className = "moderation-button confirm";
        confirmButton.textContent = "지급 완료 처리";
        confirmButton.addEventListener("click", async () => {
          if (!confirm(`${item.memberDisplayName}님에게 ${item.amountWon.toLocaleString("ko-KR")}원을 지급 완료로 처리할까요?`)) return;
          try {
            await request(`/api/admin/referral-payouts/${item.id}/approve`, { method: "POST", body: "{}" });
            showToast("출금을 지급 완료로 처리했습니다.");
            await loadDashboard();
          } catch (error) { showToast(error.message); }
        });
        const rejectButton = document.createElement("button");
        rejectButton.className = "moderation-button danger";
        rejectButton.textContent = "거절";
        rejectButton.addEventListener("click", async () => {
          if (!confirm(`${item.memberDisplayName}님의 출금 신청을 거절할까요? 적립금은 그대로 남습니다.`)) return;
          try {
            await request(`/api/admin/referral-payouts/${item.id}/reject`, { method: "POST", body: "{}" });
            showToast("출금 신청을 거절했습니다.");
            await loadDashboard();
          } catch (error) { showToast(error.message); }
        });
        actions.append(confirmButton, rejectButton);
        row.append(actions);
      }

      container.append(row);
    });
  };

  const renderActivityLogs = logs => {
    const container = document.getElementById("activityLogList");
    container.replaceChildren();
    if (!logs.length) {
      container.innerHTML = '<div class="admin-empty">활동 로그가 없습니다.</div>';
      return;
    }
    logs.slice(0, 100).forEach(log => {
      const row = document.createElement("div");
      row.className = "activity-log-row";
      const actor = document.createElement("strong");
      actor.textContent = log.actorName;
      const detail = document.createElement("span");
      detail.textContent = `${log.action} · ${log.details || log.target}`;
      const time = document.createElement("time");
      time.textContent = formatDate(log.createdAt);
      row.append(actor, detail, time);
      container.append(row);
    });
  };

  const renderChatPolicy = policy => {
    if (!chatPolicyDirty) {
      document.getElementById("chatPinnedNoticeInput").value = policy.pinnedNotice || "";
      document.getElementById("chatBlockedWordsInput").value = (policy.blockedWords || []).join(", ");
      document.getElementById("chatSlowModeSelect").value = String(policy.slowModeSeconds || 0);
    }
    document.getElementById("chatPolicySavedAt").textContent = policy.updatedAt
      ? `마지막 저장 ${formatDate(policy.updatedAt)}`
      : "저장 기록 없음";
  };

  const saveEducationVideo = async (id, title, description, isPublished) => {
    await request(`/api/admin/education/videos/${id}`, {
      method: "PUT",
      body: JSON.stringify({ title, description, isPublished })
    });
    showToast("교육 영상 설정을 저장했습니다.");
    await loadDashboard();
  };

  const deleteEducationVideo = async (id, title) => {
    if (!confirm(`'${title}' 교육 영상을 완전히 삭제할까요?`)) return;
    await request(`/api/admin/education/videos/${id}`, { method: "DELETE" });
    showToast("교육 영상을 삭제했습니다.");
    await loadDashboard();
  };

  // 파일 업로드(멀티파트)는 request() 헬퍼가 항상 JSON Content-Type을 붙이기
  // 때문에 그대로 쓸 수 없다 — FormData를 보낼 때는 브라우저가 경계값을 포함한
  // Content-Type을 직접 만들어야 하므로 이 요청만 fetch를 따로 호출한다.
  const uploadEducationVideo = async formData => {
    const response = await fetch("/api/admin/education/videos", { method: "POST", body: formData });
    const data = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(data.error || "업로드에 실패했습니다.");
    return data;
  };

  const loadDashboard = async () => {
    try {
      if (currentUser?.role === "ChatModerator") {
        const [messages, chatPolicy, reports] = await Promise.all([
          request("/api/admin/messages"),
          request("/api/admin/chat/policy"),
          request("/api/admin/reports")
        ]);
        document.getElementById("messageStat").textContent = messages.length;
        renderMessages(messages);
        renderChatPolicy(chatPolicy);
        renderReports(reports);
        return;
      }
      const [summary, members, messages, educationVideos, security, chatPolicy, tickerMessages, reports, activityLogs, subscriptionRequests, referralPayouts] = await Promise.all([
        request("/api/admin/summary"),
        request("/api/admin/members"),
        request("/api/admin/messages"),
        request("/api/admin/education/videos"),
        request("/api/studio/config"),
        request("/api/admin/chat/policy"),
        request("/api/admin/ticker"),
        request("/api/admin/reports"),
        request("/api/admin/activity-logs"),
        request("/api/admin/subscription-requests"),
        request("/api/admin/referral-payouts")
      ]);
      document.getElementById("memberStat").textContent = summary.memberCount;
      document.getElementById("premiumStat").textContent = summary.premiumCount;
      document.getElementById("onlineStat").textContent = summary.onlineCount;
      document.getElementById("messageStat").textContent = summary.messageCount;
      document.getElementById("mutedStat").textContent = summary.mutedCount;
      document.getElementById("eduStat").textContent = educationVideos.length;
      document.getElementById("adminStreamKey").value = security.streamKey;
      renderMembers(members);
      renderMessages(messages);
      renderEducationVideos(educationVideos);
      renderChatPolicy(chatPolicy);
      renderTickerMessages(tickerMessages);
      renderReports(reports);
      renderActivityLogs(activityLogs);
      renderSubscriptionRequests(subscriptionRequests);
      renderReferralPayouts(referralPayouts);
    } catch (error) {
      if (error.status === 401 || error.status === 403) showLogin(error.message);
    }
  };

  const setMuted = async (member, muted, durationMinutes = null) => {
    await request(`/api/admin/members/${member.id}/mute`, {
      method: "POST",
      body: JSON.stringify({ muted, durationMinutes })
    });
    const durationLabel = durationMinutes === 10 ? "10분" : durationMinutes === 60 ? "1시간" : durationMinutes === 1440 ? "24시간" : "영구";
    showToast(muted ? `${member.displayName} 님의 채팅을 ${durationLabel} 제한했습니다.` : "채팅 제한을 해제했습니다.");
    await loadDashboard();
  };

  const setMemberTier = async (member, tier) => {
    await request(`/api/admin/members/${member.id}/tier`, {
      method: "PUT",
      body: JSON.stringify({ tier })
    });
    showToast(`${member.displayName} 님을 ${tier === "Premium" ? "프리미엄" : "무료"} 회원으로 변경했습니다.`);
    await loadDashboard();
  };

  const setMemberRole = async (member, role) => {
    await request(`/api/admin/members/${member.id}/role`, {
      method: "PUT",
      body: JSON.stringify({ role })
    });
    showToast(`${member.displayName} 님의 권한을 변경했습니다.`);
    await loadDashboard();
  };

  const deleteMember = async member => {
    if (!confirm(`${member.displayName} 회원을 삭제할까요? 삭제한 계정은 복구할 수 없습니다.`)) return;
    await request(`/api/admin/members/${member.id}`, { method: "DELETE" });
    showToast(`${member.displayName} 회원을 삭제했습니다.`);
    await loadDashboard();
  };

  const deleteMessage = async messageId => {
    await request(`/api/admin/messages/${messageId}`, { method: "DELETE" });
    showToast("메시지를 삭제했습니다.");
    await loadDashboard();
  };

  const deleteTickerMessage = async message => {
    if (!confirm(`'${message.text}' 스크롤 공지를 삭제할까요?`)) return;
    await request(`/api/admin/ticker/${message.id}`, { method: "DELETE" });
    showToast("스크롤 공지를 삭제했습니다.");
    await loadDashboard();
  };

  document.getElementById("tickerMessageForm").addEventListener("submit", async event => {
    event.preventDefault();
    const input = document.getElementById("tickerMessageInput");
    const errorElement = document.getElementById("tickerMessageError");
    const saveButton = document.getElementById("addTickerMessageButton");
    errorElement.classList.add("hidden");
    saveButton.disabled = true;
    saveButton.textContent = "등록 중...";
    try {
      await request("/api/admin/ticker", {
        method: "POST",
        body: JSON.stringify({ text: input.value })
      });
      input.value = "";
      showToast("스크롤 공지를 등록했습니다.");
      await loadDashboard();
    } catch (error) {
      errorElement.textContent = error.message;
      errorElement.classList.remove("hidden");
    } finally {
      saveButton.disabled = false;
      saveButton.textContent = "공지 등록";
    }
  });

  document.getElementById("eduUploadForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const titleInput = document.getElementById("eduUploadTitle");
    const descriptionInput = document.getElementById("eduUploadDescription");
    const fileInput = document.getElementById("eduUploadFile");
    const errorElement = document.getElementById("eduUploadError");
    const progressElement = document.getElementById("eduUploadProgress");
    const uploadButton = document.getElementById("eduUploadButton");
    errorElement.classList.add("hidden");
    const file = fileInput.files?.[0];
    if (!file) {
      errorElement.textContent = "업로드할 영상 파일을 선택해 주세요.";
      errorElement.classList.remove("hidden");
      return;
    }
    if (stripTags(titleInput.innerHTML).length < 2) {
      errorElement.textContent = "제목을 2자 이상 입력해 주세요.";
      errorElement.classList.remove("hidden");
      return;
    }
    const formData = new FormData();
    formData.append("title", titleInput.innerHTML);
    formData.append("description", descriptionInput.innerHTML);
    formData.append("file", file);

    uploadButton.disabled = true;
    uploadButton.textContent = "업로드 중...";
    progressElement.textContent = `${formatFileSize(file.size)} 업로드 중 — 파일 크기에 따라 몇 분 걸릴 수 있습니다.`;
    progressElement.classList.remove("hidden");
    try {
      await uploadEducationVideo(formData);
      titleInput.innerHTML = "";
      descriptionInput.innerHTML = "";
      fileInput.value = "";
      showToast("교육 영상을 업로드했습니다.");
      await loadDashboard();
    } catch (error) {
      errorElement.textContent = error.message;
      errorElement.classList.remove("hidden");
    } finally {
      uploadButton.disabled = false;
      uploadButton.textContent = "영상 업로드";
      progressElement.classList.add("hidden");
    }
  });

  wireRichTextToolbar("eduUploadTitle", "eduUploadTitleColor", "eduUploadTitleSize", { singleLine: true });
  wireRichTextToolbar("eduUploadDescription", "eduUploadDescColor", "eduUploadDescSize");

  document.querySelectorAll("#chatPolicyForm textarea, #chatPolicyForm select").forEach(input => {
    input.addEventListener("input", () => { chatPolicyDirty = true; });
    input.addEventListener("change", () => { chatPolicyDirty = true; });
  });

  document.getElementById("chatPolicyForm").addEventListener("submit", async event => {
    event.preventDefault();
    const errorElement = document.getElementById("chatPolicyError");
    const saveButton = document.getElementById("saveChatPolicyButton");
    errorElement.classList.add("hidden");
    saveButton.disabled = true;
    saveButton.textContent = "저장 중...";
    try {
      const blockedWords = document.getElementById("chatBlockedWordsInput").value
        .split(/[\n,]+/)
        .map(word => word.trim())
        .filter(Boolean);
      const policy = await request("/api/admin/chat/policy", {
        method: "PUT",
        body: JSON.stringify({
          pinnedNotice: document.getElementById("chatPinnedNoticeInput").value,
          slowModeSeconds: Number(document.getElementById("chatSlowModeSelect").value),
          blockedWords
        })
      });
      chatPolicyDirty = false;
      renderChatPolicy(policy);
      showToast("채팅 운영정책을 저장하고 실시간 적용했습니다.");
    } catch (error) {
      errorElement.textContent = error.message;
      errorElement.classList.remove("hidden");
    } finally {
      saveButton.disabled = false;
      saveButton.textContent = "정책 저장";
    }
  });

  document.getElementById("adminLoginForm").addEventListener("submit", async event => {
    event.preventDefault();
    loginError.classList.add("hidden");
    try {
      const result = await request("/api/auth/login", {
        method: "POST",
        body: JSON.stringify({
          username: document.getElementById("adminUsername").value,
          password: document.getElementById("adminPassword").value
        })
      });
      if (!["Admin", "ChatModerator"].includes(result.user.role)) {
        await request("/api/auth/logout", { method: "POST", body: "{}" });
        throw new Error("관리 권한이 있는 계정으로 로그인해 주세요.");
      }
      showDashboard(result.user);
      await loadDashboard();
    } catch (error) {
      showLogin(error.message);
    }
  });

  document.getElementById("adminRefreshButton").addEventListener("click", loadDashboard);

  // 상단 제목 탭: 누르면 해당 관리 카드로 스크롤 이동하고, 눌린 탭만 강조 표시한다.
  document.querySelectorAll(".admin-tab-button").forEach(button => {
    button.addEventListener("click", () => {
      const target = document.getElementById(button.dataset.tabTarget);
      if (!target) return;
      document.querySelectorAll(".admin-tab-button").forEach(other => other.classList.remove("active"));
      button.classList.add("active");
      target.scrollIntoView({ behavior: "smooth", block: "start" });
    });
  });
  document.getElementById("adminPasswordForm").addEventListener("submit", async event => {
    event.preventDefault();
    const errorElement = document.getElementById("adminPasswordError");
    const currentPassword = document.getElementById("currentAdminPassword").value;
    const newPassword = document.getElementById("newAdminPassword").value;
    const confirmation = document.getElementById("confirmAdminPassword").value;
    errorElement.classList.add("hidden");

    if (newPassword !== confirmation) {
      errorElement.textContent = "새 비밀번호 확인이 일치하지 않습니다.";
      errorElement.classList.remove("hidden");
      return;
    }

    try {
      await request("/api/admin/password", {
        method: "POST",
        body: JSON.stringify({ currentPassword, newPassword })
      });
      event.currentTarget.reset();
      showToast("운영자 비밀번호를 변경했습니다.");
    } catch (error) {
      errorElement.textContent = error.message;
      errorElement.classList.remove("hidden");
    }
  });

  document.getElementById("toggleAdminStreamKey").addEventListener("click", event => {
    const input = document.getElementById("adminStreamKey");
    const visible = input.type === "text";
    input.type = visible ? "password" : "text";
    event.currentTarget.textContent = visible ? "보기" : "숨기기";
  });

  document.getElementById("copyAdminStreamKey").addEventListener("click", async () => {
    await navigator.clipboard.writeText(document.getElementById("adminStreamKey").value);
    showToast("송출 보안키를 복사했습니다.");
  });

  document.getElementById("rotateBroadcastKey").addEventListener("click", async event => {
    if (!confirm("새 송출 보안키를 발급할까요? 이전 키로는 다음 방송을 시작할 수 없습니다.")) return;
    event.currentTarget.disabled = true;
    try {
      const result = await request("/api/admin/broadcast-key/rotate", { method: "POST", body: "{}" });
      document.getElementById("adminStreamKey").value = result.streamKey;
      showToast("새 송출 보안키를 발급했습니다.");
    } catch (error) {
      showToast(error.message);
    } finally {
      event.currentTarget.disabled = false;
    }
  });

  document.getElementById("adminLogoutButton").addEventListener("click", async () => {
    await request("/api/auth/logout", { method: "POST", body: "{}" });
    showLogin();
  });

  window.addEventListener("load", async () => {
    try {
      const result = await request("/api/auth/me");
      if (result.isAuthenticated && ["Admin", "ChatModerator"].includes(result.user.role)) {
        showDashboard(result.user);
        await loadDashboard();
      } else {
        showLogin(result.isAuthenticated ? "관리 권한이 있는 계정으로 로그인해 주세요." : "");
      }
    } catch { showLogin(); }
  });
})();
