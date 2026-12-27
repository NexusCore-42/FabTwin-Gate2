import { lazy, StrictMode, Suspense } from "react";
import { createRoot } from "react-dom/client";
import { LanguageProvider } from "./live/language";
import { App } from "./app/App";
import "./styles/base.css";
import "./styles/workspace.css";

const LiveStudio = lazy(() => import("./live/LiveStudio"));
createRoot(document.getElementById("root")!).render(
  <StrictMode><LanguageProvider>{/^\/live\/?$/.test(location.pathname)
    ? <Suspense fallback={<main className="boot-screen">Opening FabTwin…</main>}><LiveStudio /></Suspense>
    : <App />}</LanguageProvider></StrictMode>,
);
