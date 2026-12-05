(() => {
  const elements = {
    grid: document.getElementById("eduGrid"),
    empty: document.getElementById("eduEmpty"),
    count: document.getElementById("eduCountBadge"),
    memberButton: document.getElementById("eduMemberButton"),
    authModal: document.getElementById("eduAuthModal"),
    loginPanel: document.getElementById("eduLoginPanel"),
    accountPanel: document.getElementById("eduAccountPanel"),
    authError: document.getElementById("eduAuthError"),
    accountTier: document.getElementById("eduAccountTier"),
    accessNotice: document.getElementById("eduAccessNotice"),
    playerModal: document.getElementById("eduPlayerModal"),
    player: document.getElementById("eduVideo"),
    playerError: document.getElementById("eduPlayerError")
  };
  let currentUser = null;
  let pendingVideo = null;

  const request = async (url, options = {}) => {
    const response = await fetch(url, { cache: "no-store", ...options, headers: { "Content-Type": "application/json", ...(options.headers || {}) } });
    const data = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(data.error || "요청을 처리하지 못했습니다.");
    return data;
  };

  const formatDate = value => new Intl.DateTimeFormat("ko-KR", {
    year: "numeric", month: "long", day: "numeric", hour: "2-digit", minute: "2-digit", hour12: false
  }).format(new Date(value));

  const formatViewCount = count => `조회 ${(count || 0).toLocaleString("ko-KR")}`;

  // 관리자가 교육 영상 설명에 글자 색상·크기 서식을 넣을 수 있게 되면서, 설명을
  // 그대로 innerHTML로 표시해야 한다. 허용한 태그·style 속성(color, font-size)만
  // 남기고 나머지는 전부 제거해서 혹시 모를 스크립트 삽입을 막는다.
  const ALLOWED_RICH_TEXT_TAGS = new Set(["SPAN", "B", "STRONG", "I", "EM", "U", "BR", "DIV", "P"]);
  const sanitizeRichText = html => {
    const template = document.createElement("template");
    template.innerHTML = html || "";
    const clean = node => {
      [...node.childNodes].forEach(child => {
        if (child.nodeType === Node.ELEMENT_NODE) {
          if (!ALLOWED_RICH_TEXT_TAGS.has(child.tagName)) {
            child.replaceWith(document.createTextNode(child.textContent));
            return;
          }
          [...child.attributes].forEach(attr => {
            if (attr.name.toLowerCase() !== "style") child.removeAttribute(attr.name);
          });
          const style = child.getAttribute("style");
          if (style) {
            const color = /color\s*:\s*([^;]+)/i.exec(style);
            const fontSize = /font-size\s*:\s*([^;]+)/i.exec(style);
            const safe = [];
            if (color) safe.push(`color:${color[1].trim()}`);
            if (fontSize) safe.push(`font-size:${fontSize[1].trim()}`);
            if (safe.length) child.setAttribute("style", safe.join(";"));
            else child.removeAttribute("style");
          }
          clean(child);
        } else if (child.nodeType !== Node.TEXT_NODE) {
          child.remove();
        }
      });
    };
    clean(template.content);
    return template.innerHTML;
  };

  const openAuth = () => {
    elements.loginPanel.classList.toggle("hidden", Boolean(currentUser));
    elements.accountPanel.classList.toggle("hidden", !currentUser);
    if (currentUser) {
      document.getElementById("eduAccountName").textContent = currentUser.displayName;
      document.getElementById("eduAccountUsername").textContent = `@${currentUser.username}`;
      document.getElementById("eduAccountAvatar").textContent = currentUser.displayName.slice(0, 2).toUpperCase();
      elements.accountTier.textContent = currentUser.tierLabel || "회원";
      elements.accountTier.classList.toggle("premium", Boolean(currentUser.canWatchEducation));
      elements.accessNotice.classList.toggle("hidden", Boolean(currentUser.canWatchEducation));
    }
    elements.authModal.classList.remove("hidden");
    document.body.classList.add("modal-open");
  };

  const closeAuth = () => {
    elements.authModal.classList.add("hidden");
    elements.authError.classList.add("hidden");
    document.body.classList.remove("modal-open");
  };

  const renderMember = () => {
    elements.memberButton.textContent = currentUser ? `${currentUser.displayName} 님` : "로그인 · 회원가입";
    elements.memberButton.classList.toggle("signed-in", Boolean(currentUser));
  };

  const playVideo = video => {
    // 교육 영상은 라이브·다시보기와 같은 정회원 전용 콘텐츠다. 신규 가입 회원은
    // 1주일 무료체험 기간에는 canWatchEducation이 true라 정회원처럼 볼 수 있고,
    // 체험이 끝나거나 비로그인 상태면 안내창을 띄운다.
    if (!currentUser) {
      pendingVideo = video;
      openAuth();
      return;
    }
    if (!currentUser.canWatchEducation) {
      pendingVideo = null;
      openAuth();
      return;
    }
    document.getElementById("eduPlayerTitle").innerHTML = sanitizeRichText(video.title);
    document.getElementById("eduPlayerMeta").textContent = formatDate(video.uploadedAt);
    document.getElementById("eduPlayerDescription").innerHTML = sanitizeRichText(video.description || "");
    elements.playerError.classList.add("hidden");
    elements.player.src = video.videoUrl;
    elements.playerModal.classList.remove("hidden");
    elements.playerModal.setAttribute("aria-hidden", "false");
    document.body.classList.add("modal-open");
    elements.player.play().catch(() => {});

    // 재생이 실제로 시작될 때 한 번만 조회수를 올린다. 영상 스트리밍 엔드포인트는
    // Range 요청으로 여러 번 호출되므로 거기서 집계하면 중복 카운트된다.
    request(`/api/education/videos/${video.id}/view`, { method: "POST", body: "{}" })
      .then(updated => {
        if (!updated) return;
        video.viewCount = updated.viewCount;
        const card = elements.grid.querySelector(`[data-video-id="${video.id}"] .replay-view-count`);
        if (card) card.textContent = formatViewCount(updated.viewCount);
      })
      .catch(() => {});
  };

  const closePlayer = () => {
    elements.player.pause();
    elements.player.removeAttribute("src");
    elements.player.load();
    elements.playerModal.classList.add("hidden");
    elements.playerModal.setAttribute("aria-hidden", "true");
    document.body.classList.remove("modal-open");
  };

  const renderVideos = videos => {
    elements.grid.replaceChildren();
    elements.count.textContent = `영상 ${videos.length}개`;
    elements.empty.classList.toggle("hidden", videos.length > 0);
    elements.grid.classList.toggle("hidden", videos.length === 0);

    videos.forEach(video => {
      const card = document.createElement("button");
      card.type = "button";
      card.className = "replay-card";
      card.dataset.videoId = video.id;
      const thumbnail = document.createElement("div");
      thumbnail.className = "replay-thumbnail";
      const image = document.createElement("img");
      image.src = video.thumbnailUrl;
      image.alt = "";
      const play = document.createElement("span");
      play.className = "replay-play-icon";
      play.textContent = "▶";
      thumbnail.append(image, play);

      const copy = document.createElement("div");
      copy.className = "replay-copy";
      const title = document.createElement("strong");
      title.innerHTML = sanitizeRichText(video.title);
      const metaRow = document.createElement("div");
      metaRow.className = "replay-meta-row";
      const date = document.createElement("span");
      date.className = "replay-date";
      date.textContent = formatDate(video.uploadedAt);
      const views = document.createElement("span");
      views.className = "replay-view-count";
      views.textContent = formatViewCount(video.viewCount);
      metaRow.append(date, views);
      copy.append(title, metaRow);
      card.append(thumbnail, copy);
      card.addEventListener("click", () => playVideo(video));
      elements.grid.append(card);
    });
  };

  elements.memberButton.addEventListener("click", openAuth);
  document.getElementById("eduAuthClose").addEventListener("click", closeAuth);
  document.getElementById("eduPlayerClose").addEventListener("click", closePlayer);
  elements.authModal.addEventListener("click", event => { if (event.target === elements.authModal) closeAuth(); });
  elements.playerModal.addEventListener("click", event => { if (event.target === elements.playerModal) closePlayer(); });
  document.addEventListener("keydown", event => { if (event.key === "Escape") { closeAuth(); closePlayer(); } });

  document.getElementById("eduLoginForm").addEventListener("submit", async event => {
    event.preventDefault();
    elements.authError.classList.add("hidden");
    try {
      const result = await request("/api/auth/login", {
        method: "POST",
        body: JSON.stringify({ username: document.getElementById("eduUsername").value, password: document.getElementById("eduPassword").value })
      });
      currentUser = result.user;
      renderMember();
      if (pendingVideo && currentUser.canWatchEducation) {
        const video = pendingVideo;
        pendingVideo = null;
        closeAuth();
        playVideo(video);
      } else if (currentUser.canWatchEducation) {
        closeAuth();
      } else {
        pendingVideo = null;
        openAuth();
      }
    } catch (error) {
      elements.authError.textContent = error.message;
      elements.authError.classList.remove("hidden");
    }
  });

  document.getElementById("eduLogoutButton").addEventListener("click", async () => {
    await request("/api/auth/logout", { method: "POST", body: "{}" });
    currentUser = null;
    renderMember();
    closeAuth();
  });

  elements.player.addEventListener("error", () => {
    elements.playerError.textContent = "영상을 불러오지 못했습니다. 잠시 후 다시 시도해 주세요.";
    elements.playerError.classList.remove("hidden");
  });

  window.addEventListener("load", async () => {
    try {
      const [auth, videos] = await Promise.all([request("/api/auth/me"), request("/api/education/videos")]);
      currentUser = auth.isAuthenticated ? auth.user : null;
      renderMember();
      renderVideos(videos);
    } catch {
      elements.empty.classList.remove("hidden");
    }
  });
})();
