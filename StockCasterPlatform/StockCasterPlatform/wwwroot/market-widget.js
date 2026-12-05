// 나스닥·국제유가·금·항셍지수 탭을 눌러 TradingView 무료 위젯의 심볼을 바꿔가며
// 보여준다. 시세 데이터는 TradingView 쪽 서버가 그려주므로 우리 서버는 직접
// 다루지 않는다. 상업용 사이트에도 무료로 쓸 수 있지만 위젯 하단에 TradingView
// 저작권 표시가 붙는 것이 정책이다.
//
// 처음에는 이 스크립트가 동적으로 만든 <script> 태그의 텍스트(JSON 설정)를
// TradingView의 embed-widget-advanced-chart.js가 document.currentScript로
// 읽어가는 방식으로 짰었는데, appendChild로 삽입한 스크립트는 브라우저가
// document.currentScript를 null로 처리해서 설정을 못 읽고 항상 위젯 기본
// 심볼(애플)만 뜨는 문제가 있었다. 그래서 설정을 함수 인자로 바로 넘기는
// tv.js의 TradingView.widget(...) 생성자 방식으로 바꿨다 — 이 방식은
// document.currentScript에 의존하지 않아 심볼 전환이 항상 정확하게 먹는다.
(() => {
  const card = document.querySelector('.market-card');
  const container = document.getElementById('marketWidget');
  const tabs = document.querySelectorAll('.market-tab');
  const toggleButton = document.getElementById('marketToggleButton');
  if (!card || !container || !tabs.length || !toggleButton) return;

  // member-chat.js가 로그인 상태를 확인/변경할 때마다 이 이벤트를 쏴준다
  // (처음 페이지를 열어 로그인 여부를 막 확인했을 때도 포함). "차트 보기"는
  // 라이브 방송과 같은 정회원 전용 기능이라, 비로그인 방문자뿐 아니라 등급이
  // 없는(체험 기간이 끝난) 무료회원에게도 버튼 자체를 숨긴다. 로그인해도
  // 차트가 바로 나오지는 않고, 그 버튼을 눌러야만 카드가 열리며 그때 처음
  // 차트를 그린다.
  let chartStarted = false;

  function activeSymbol() {
    const active = Array.from(tabs).find((tab) => tab.classList.contains('active')) || tabs[0];
    return active.dataset.symbol;
  }

  // 카드가 있는 스크롤 영역이 페이지 전체(모바일)일 수도, content-column
  // 내부(데스크톱, viewing-chart일 때)일 수도 있어서 스크롤 대상을 직접
  // 계산하지 않고 scrollIntoView에 맡긴다 — 브라우저가 실제로 스크롤 가능한
  // 조상을 알아서 찾아 그 안에서 스크롤해준다. scroll-margin-top(styles.css)
  // 이 고정 헤더에 가리지 않도록 여유를 잡아준다.
  function scrollToCard() {
    card.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  function setCardOpen(open) {
    card.classList.toggle('hidden', !open);
    toggleButton.setAttribute('aria-pressed', String(open));
    toggleButton.textContent = open ? '📈 차트 닫기' : '📈 차트 보기';
    toggleButton.classList.toggle('active', open);
    // 초대형 화면(극장 모드) 중에는 방금까지 보던 게 방송인지 차트인지에 따라
    // 어느 쪽을 꽉 채워 보여줄지 CSS가 이 클래스로 구분한다.
    document.body.classList.toggle('viewing-chart', open);
    // 상단 메뉴에서도 지금 보고 있는 게 "라이브"인지 "차트 보기"인지에 맞춰
    // 진하게 표시되는 탭이 바뀌어야 한다. 차트를 열면 "차트 보기"가, 닫으면
    // 다시 "라이브"가 활성 탭이 된다.
    document.getElementById('navLiveLink')?.classList.toggle('active', !open);
    document.getElementById('navChartLink')?.classList.toggle('active', open);
    if (open && !chartStarted) {
      chartStarted = true;
      // 방금 hidden 클래스를 뗀 직후라 컨테이너가 아직 레이아웃 반영 전(너비 0)일
      // 수 있다. TradingView의 autosize는 생성 시점의 컨테이너 크기를 그대로
      // 굳혀버려서, 그 상태로 그리면 위젯이 엉뚱하게 넓게 잡혀 페이지에 가로
      // 스크롤이 생기는 문제가 있었다. 브라우저가 실제로 한 번 그리고 난
      // 다음(rAF 두 번)에 위젯을 만들어서 정확한 너비를 읽게 한다.
      requestAnimationFrame(() => {
        requestAnimationFrame(() => {
          withTradingViewLibrary(() => renderChart(activeSymbol()));
        });
      });
    }
  }

  // 헤더 메뉴의 "차트 보기" 링크(다른 페이지에선 /live#marketCard, 이 페이지 안에서는
  // #marketCard)로 들어왔을 때 자동으로 차트를 열어준다. 비로그인 상태면 로그인창을
  // 먼저 띄우고, 로그인이 끝나서 auth-changed가 다시 오면 그때 열어준다(한 번만).
  let hashChartConsumed = false;
  function tryAutoOpenFromHash(canView) {
    if (hashChartConsumed || window.location.hash !== '#marketCard') return;
    if (!canView) {
      document.getElementById('memberButton')?.click();
      return;
    }
    hashChartConsumed = true;
    if (card.classList.contains('hidden')) setCardOpen(true);
    requestAnimationFrame(() => scrollToCard());
  }

  window.addEventListener('stockcaster:auth-changed', (event) => {
    const user = event.detail && event.detail.user;
    // 차트보기는 정회원 전용이라 로그인 여부만이 아니라 canWatchLive(정회원 또는
    // 무료체험 기간 중)까지 함께 확인한다. 라이브 방송 시청 권한과 같은 조건이다.
    const canView = Boolean(user && user.canWatchLive);
    toggleButton.classList.toggle('hidden', !canView);
    if (!canView) setCardOpen(false);
    tryAutoOpenFromHash(canView);
  });

  toggleButton.addEventListener('click', () => {
    setCardOpen(card.classList.contains('hidden'));
  });

  // 상단 메뉴의 "차트 보기" 링크 — live.html 안에서 바로 눌렀을 때는 페이지 이동
  // 없이 그 자리에서 차트를 열고 스크롤해서 보여준다. 버튼이 숨겨져 있다는 건
  // 비로그인 또는 시청 권한이 없는 상태라는 뜻이므로 로그인/등급 안내 모달을 띈다.
  document.getElementById('navChartLink')?.addEventListener('click', (event) => {
    event.preventDefault();
    if (toggleButton.classList.contains('hidden')) {
      document.getElementById('memberButton')?.click();
      return;
    }
    setCardOpen(true);
    scrollToCard();
  });

  let tvLoading = false;
  let tvReadyCallbacks = [];

  function withTradingViewLibrary(callback) {
    if (window.TradingView && window.TradingView.widget) {
      callback();
      return;
    }
    tvReadyCallbacks.push(callback);
    if (tvLoading) return;
    tvLoading = true;

    const script = document.createElement('script');
    script.src = 'https://s3.tradingview.com/tv.js';
    script.async = true;
    script.onload = () => {
      const callbacks = tvReadyCallbacks;
      tvReadyCallbacks = [];
      callbacks.forEach((cb) => cb());
    };
    document.head.appendChild(script);
  }

  // 기본으로 함께 띄우는 보조지표: 볼린저밴드(20,2)·MACD(12,26,9)는 TradingView
  // 기본값이 이미 원하는 설정과 같아 별도 조정이 필요 없다. Slow Stochastic만
  // 기본값(14,3,3) 대신 12,5,5로 덮어쓴다.
  const DEFAULT_STUDIES = ['BB@tv-basicstudies', 'MACD@tv-basicstudies', 'Stochastic@tv-basicstudies'];
  const DEFAULT_STUDY_OVERRIDES = {
    'stochastic.%k length': 12,
    'stochastic.%k smoothing': 5,
    'stochastic.%d smoothing': 5
  };

  function renderChart(symbol) {
    container.innerHTML = '';
    // TradingView.widget이 내부적으로 container_id를 document.getElementById로
    // 찾기 때문에, 방금 비운 컨테이너의 id는 그대로 유지된다.
    new window.TradingView.widget({
      autosize: true,
      symbol,
      interval: 'D',
      timezone: 'Asia/Seoul',
      theme: 'light',
      style: '1',
      locale: 'kr',
      toolbar_bg: '#ffffff',
      enable_publishing: false,
      // 4개 탭은 자주 찾는 종목 바로가기일 뿐, 회원은 차트 상단 검색창으로
      // 아무 종목이나(국내외 개별 종목·지수·원자재·코인 등) 직접 찾아 바꿔볼 수
      // 있게 true로 켠다.
      allow_symbol_change: true,
      hide_side_toolbar: false,
      studies: DEFAULT_STUDIES,
      studies_overrides: DEFAULT_STUDY_OVERRIDES,
      container_id: 'marketWidget'
    });
  }

  tabs.forEach((tab) => {
    tab.addEventListener('click', () => {
      if (tab.classList.contains('active')) return;
      tabs.forEach((t) => {
        t.classList.remove('active');
        t.setAttribute('aria-selected', 'false');
      });
      tab.classList.add('active');
      tab.setAttribute('aria-selected', 'true');
      withTradingViewLibrary(() => renderChart(tab.dataset.symbol));
    });
  });
})();
