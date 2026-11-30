(() => {
  const prefersReducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
  const reduced = prefersReducedMotion.matches;

  const hasGsap = typeof window.gsap !== 'undefined';
  const hasScrollTrigger = typeof window.ScrollTrigger !== 'undefined';
  const hasSplitText = typeof window.SplitText !== 'undefined';
  const hasLenis = typeof window.Lenis !== 'undefined';
  const hasAnime = typeof window.anime !== 'undefined' && typeof window.anime.animate === 'function';

  if (hasGsap && hasScrollTrigger) {
    window.gsap.registerPlugin(window.ScrollTrigger);
  }
  if (hasGsap && hasSplitText) {
    window.gsap.registerPlugin(window.SplitText);
  }

  // 1. Lenis inertial smooth scrolling synchronized with GSAP ScrollTrigger
  // Disable Lenis on multi-pane admin workspace so left nav & main pane scroll independently without interference
  const isAdminWorkspace = Boolean(document.querySelector('.admin-shell'));
  let lenis = null;
  if (hasLenis && !reduced && !isAdminWorkspace) {
    lenis = new window.Lenis({
      duration: 1.08,
      easing: (t) => Math.min(1, 1.001 - Math.pow(2, -10 * t)),
      smoothWheel: true,
      allowNestedScroll: true
    });

    if (hasGsap && hasScrollTrigger) {
      lenis.on('scroll', window.ScrollTrigger.update);
      window.gsap.ticker.add((time) => {
        lenis.raf(time * 1000);
      });
      window.gsap.ticker.lagSmoothing(0);
    } else {
      const raf = (time) => {
        lenis.raf(time);
        requestAnimationFrame(raf);
      };
      requestAnimationFrame(raf);
    }

    // Smooth anchor navigation inside current page
    document.addEventListener('click', (e) => {
      const link = e.target.closest('a[href^="#"], a[href^="/#"]');
      if (!link) return;
      const href = link.getAttribute('href') || '';
      const hashIdx = href.indexOf('#');
      if (hashIdx === -1) return;
      if (href.startsWith('/#') && window.location.pathname !== '/') return;
      const id = href.slice(hashIdx);
      const target = id.length > 1 ? document.querySelector(id) : null;
      if (!target) return;
      e.preventDefault();
      lenis.scrollTo(target, { offset: -76 });
    });
  }

  window.__LIBRARYHUB_LENIS__ = lenis;

  if (reduced) {
    document.documentElement.classList.add('reduced-motion');
    return;
  }

  // 2. Hero Editorial Title reveal via GSAP SplitText (transform + opacity only)
  if (hasGsap) {
    const heroTitle = document.querySelector('.rh-title');
    if (heroTitle) {
      if (hasSplitText && document.fonts?.ready) {
        document.fonts.ready.then(() => {
          try {
            const split = new window.SplitText(heroTitle, { type: 'words,chars' });
            window.gsap.from(split.chars, {
              y: 26,
              opacity: 0,
              duration: 0.72,
              stagger: 0.022,
              ease: 'power3.out',
              clearProps: 'transform,opacity'
            });
          } catch {
            window.gsap.from(heroTitle, { y: 18, opacity: 0, duration: 0.65, ease: 'power3.out', clearProps: 'transform,opacity' });
          }
        });
      } else {
        window.gsap.from(heroTitle, { y: 18, opacity: 0, duration: 0.65, ease: 'power3.out', clearProps: 'transform,opacity' });
      }
    }

    const heroSub = document.querySelector('.rh-subtitle');
    if (heroSub) {
      window.gsap.from(heroSub, { y: 14, opacity: 0, duration: 0.65, delay: 0.16, ease: 'power2.out', clearProps: 'transform,opacity' });
    }
  }

  // 3. ScrollTrigger.batch subtle entrance on editorial cards (compositor transform + opacity only)
  if (hasGsap && hasScrollTrigger) {
    const revealGroups = [
      '.pp-pillar-item',
      '.category-card',
      '#catalog .book-card',
      '#new-arrivals .book-card',
      '.bento-card',
      '.metric'
    ];

    revealGroups.forEach((selector) => {
      const els = Array.from(document.querySelectorAll(selector));
      if (!els.length) return;

      // Only hide cards below the initial viewport so above-the-fold renders instantly
      const vh = window.innerHeight || 900;
      const belowFold = els.filter((el) => el.getBoundingClientRect().top > vh * 0.96);
      if (!belowFold.length) return;

      window.gsap.set(belowFold, { y: 22, opacity: 0, willChange: 'transform,opacity' });

      window.ScrollTrigger.batch(belowFold, {
        start: 'top 92%',
        once: true,
        onEnter: (batch) => {
          window.gsap.to(batch, {
            y: 0,
            opacity: 1,
            duration: 0.58,
            stagger: 0.055,
            ease: 'power3.out',
            clearProps: 'transform,opacity,willChange'
          });
        }
      });
    });

    const banner = document.querySelector('.pp-community-banner');
    if (banner) {
      window.gsap.from(banner, {
        y: 28,
        opacity: 0,
        duration: 0.72,
        ease: 'power3.out',
        clearProps: 'transform,opacity',
        scrollTrigger: {
          trigger: banner,
          start: 'top 90%',
          once: true
        }
      });
    }
  }

  // 4. anime.js v4 smooth numeric counter tween on catalog KPI stats
  if (hasAnime) {
    const statsEls = Array.from(document.querySelectorAll('.hero-stats strong'));
    if (statsEls.length) {
      const animateCounters = () => {
        statsEls.forEach((el) => {
          if (el.dataset.counted === '1') return;
          const raw = (el.textContent || '').trim();
          const match = raw.match(/^([\d.,]+)(.*)$/);
          if (!match) return;
          const num = parseInt(match[1].replace(/[.,]/g, ''), 10);
          if (!Number.isFinite(num) || num <= 0) return;
          const suffix = match[2] || '';
          el.dataset.counted = '1';
          const state = { val: 0 };
          window.anime.animate(state, {
            val: num,
            duration: 1050,
            ease: 'outExpo',
            onUpdate: () => {
              el.textContent = Math.round(state.val).toLocaleString('vi-VN') + suffix;
            },
            onComplete: () => {
              el.textContent = raw;
            }
          });
        });
      };

      if ('IntersectionObserver' in window) {
        const io = new IntersectionObserver((entries) => {
          if (entries.some((e) => e.isIntersecting)) {
            animateCounters();
            io.disconnect();
          }
        }, { threshold: 0.25 });
        const statsWrap = document.querySelector('.hero-stats');
        if (statsWrap) io.observe(statsWrap);
      } else {
        animateCounters();
      }
    }
  }
})();
