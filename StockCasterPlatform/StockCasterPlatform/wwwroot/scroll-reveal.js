// 랜딩페이지 스크롤 진입 애니메이션
// .landing-section 및 카드형 요소에 살짝 올라오는 페이드인 효과를 준다.
// JS가 실패해도 CSS 기본값(opacity:1)이라 콘텐츠는 항상 보인다.
(() => {
  const targets = document.querySelectorAll(
    ".landing-section, .service-card, .journey-grid > li, .membership-cards > article, .cloud-card, .faq-list > details"
  );
  if (!targets.length) return;

  if (!("IntersectionObserver" in window)) {
    targets.forEach((el) => el.classList.add("landing-reveal", "is-visible"));
    return;
  }

  const groups = new Map();
  targets.forEach((el) => {
    el.classList.add("landing-reveal");
    const parent = el.parentElement;
    const key = parent && (el.matches(".landing-section") ? el : parent);
    const index = groups.has(key) ? groups.get(key) : 0;
    groups.set(key, index + 1);
    if (!el.matches(".landing-section")) {
      el.style.transitionDelay = Math.min(index * 70, 280) + "ms";
    }
  });

  const observer = new IntersectionObserver(
    (entries) => {
      entries.forEach((entry) => {
        if (entry.isIntersecting) {
          entry.target.classList.add("is-visible");
          observer.unobserve(entry.target);
        }
      });
    },
    { threshold: 0.12, rootMargin: "0px 0px -40px 0px" }
  );

  targets.forEach((el) => observer.observe(el));
})();
