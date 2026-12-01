"use client";

import Image from "next/image";
import { useEffect, useState } from "react";

/** Brief startup screen while the browser finishes loading the office. */
export function StartupSplash() {
  const [ready, setReady] = useState(false);
  const [visible, setVisible] = useState(true);

  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | undefined;
    const started = performance.now();
    const finish = () => {
      const remaining = Math.max(0, 850 - (performance.now() - started));
      timer = setTimeout(() => setReady(true), remaining);
    };

    if (document.readyState === "complete") finish();
    else window.addEventListener("load", finish, { once: true });

    return () => {
      window.removeEventListener("load", finish);
      if (timer) clearTimeout(timer);
    };
  }, []);

  useEffect(() => {
    if (!ready) return;
    const timer = setTimeout(() => setVisible(false), 420);
    return () => clearTimeout(timer);
  }, [ready]);

  if (!visible) return null;

  return (
    <div className={`startup-splash${ready ? " startup-splash--exit" : ""}`} role="status" aria-label="Loading Claude Office Visualizer">
      <div className="startup-splash__scene" aria-hidden="true">
        <span className="startup-splash__glow" />
        <Image src="/icon.svg" width={112} height={112} alt="" className="startup-splash__icon" priority />
        <span className="startup-splash__floor" />
      </div>
      <div className="startup-splash__title">CLAUDE OFFICE</div>
      <div className="startup-splash__subtitle">VISUALIZER</div>
      <div className="startup-splash__track" aria-hidden="true"><span /></div>
      <span className="startup-splash__loading">Starting the office…</span>
    </div>
  );
}
