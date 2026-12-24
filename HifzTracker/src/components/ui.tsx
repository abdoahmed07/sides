"use client";
import { useState, type ButtonHTMLAttributes, type ReactNode } from "react";
import { t } from "@/i18n";
import { useLang } from "@/i18n/react";

export function Card({ children, className = "" }: { children: ReactNode; className?: string }) {
  return <section className={`rounded-2xl border border-border bg-surface p-4 ${className}`}>{children}</section>;
}

type Variant = "primary" | "secondary" | "ghost" | "danger";
const VARIANTS: Record<Variant, string> = {
  primary: "bg-accent text-accent-text hover:opacity-90",
  secondary: "border border-border bg-surface hover:bg-surface-2",
  ghost: "text-muted hover:text-text hover:bg-surface-2",
  danger: "border border-border text-danger hover:bg-danger-soft",
};

export function Button({
  variant = "secondary",
  className = "",
  ...props
}: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: Variant }) {
  return (
    <button
      {...props}
      className={`inline-flex min-h-10 items-center justify-center gap-2 whitespace-nowrap rounded-xl px-4 text-sm font-medium transition disabled:cursor-not-allowed disabled:opacity-50 ${VARIANTS[variant]} ${className}`}
    />
  );
}

export function PageTitle({ title, subtitle, action }: { title: string; subtitle?: ReactNode; action?: ReactNode }) {
  return (
    <header className="mb-5 flex items-end justify-between gap-3">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">{title}</h1>
        {subtitle && <p className="mt-1 text-sm text-muted">{subtitle}</p>}
      </div>
      {action}
    </header>
  );
}

export function Notice({ tone = "info", children }: { tone?: "info" | "warn" | "danger"; children: ReactNode }) {
  const cls = tone === "warn" ? "bg-warn-soft text-text" : tone === "danger" ? "bg-danger-soft text-text" : "bg-accent-soft text-text";
  return <div className={`rounded-xl px-4 py-3 text-sm leading-relaxed ${cls}`}>{children}</div>;
}

export function Field({ label, hint, children }: { label: string; hint?: ReactNode; children: ReactNode }) {
  return (
    <label className="block">
      <span className="mb-1 block text-sm font-medium">{label}</span>
      {children}
      {hint && <span className="mt-1 block text-xs text-muted">{hint}</span>}
    </label>
  );
}

export const inputCls =
  "w-full rounded-xl border border-border bg-surface px-3 py-2 text-[15px] outline-none focus:border-accent focus:ring-2 focus:ring-accent/20";

/** A number box you can clear and type in again: what you type stays while you type. Too big or small is brought within the limits, empty is as it was. Whole numbers, unless there's a `step`. */
export function NumberInput({
  value,
  onChange,
  min = 1,
  max,
  step,
  className = "",
}: {
  value: number | null;
  onChange: (n: number) => void;
  min?: number;
  max: number;
  step?: number;
  className?: string;
}) {
  const [typing, setTyping] = useState<{ text: string; before: number | null } | null>(null);
  return (
    <input
      type="number"
      min={min}
      max={max}
      step={step}
      className={`${inputCls} ${className}`}
      value={typing?.text ?? value ?? ""}
      onChange={(e) => {
        const before = typing ? typing.before : value;
        setTyping({ text: e.target.value, before });
        const n = step ? e.target.valueAsNumber : Math.round(e.target.valueAsNumber);
        if (!Number.isNaN(n)) onChange(Math.min(max, Math.max(min, n)));
        else if (before !== null) onChange(before);
      }}
      onBlur={() => setTyping(null)}
    />
  );
}

export function Spinner() {
  return <span className="inline-block h-4 w-4 animate-spin rounded-full border-2 border-current border-t-transparent" aria-hidden />;
}

export function PrivacyNote() {
  useLang();
  return (
    <p className="text-xs leading-relaxed text-muted">
      {t(
        "Privacy: only what you type here plus aggregate numbers (e.g. pages memorized, completion rate) are sent to the AI. Your daily history and ratings per page are not.",
      )}
    </p>
  );
}

/** A line icon drawn with one path, on a 24 grid. */
export function Icon({
  d,
  w = 1.9,
  size = "h-[22px] w-[22px]",
  fill,
  className = "",
}: {
  d: string;
  w?: number;
  size?: string;
  /** Filled in, instead of lines. */
  fill?: boolean;
  className?: string;
}) {
  return (
    <svg
      viewBox="0 0 24 24"
      className={`${size} shrink-0 ${className}`}
      fill={fill ? "currentColor" : "none"}
      stroke="currentColor"
      strokeWidth={w}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden
    >
      <path d={d} />
    </svg>
  );
}

/** The microphone, for `Icon`. */
export const MIC = "M12 15a3 3 0 003-3V6a3 3 0 10-6 0v6a3 3 0 003 3zM19 11a7 7 0 01-14 0M12 18v3";

/** A small line of capitals over a title. (Arabic letters join, so no space between them.) */
export const EYEBROW = "font-semibold uppercase tracking-wider rtl:tracking-normal";

/** The green card at the top of Today: the next thing to do, or the day done. */
export function GreenCard({ children }: { children: ReactNode }) {
  return (
    <section className="relative overflow-hidden rounded-3xl bg-gradient-to-br from-[#2f6b4f] to-[#3f8a66] p-6 text-white shadow-[0_14px_34px_-16px_rgba(47,107,79,.7)]">
      <span className="pointer-events-none absolute -end-10 -top-14 h-48 w-48 rounded-full bg-white/10" aria-hidden />
      <div className="relative">{children}</div>
    </section>
  );
}

/** The main button under a page you recite, and one that can stand beside it. */
export const MAIN =
  "relative flex h-11 min-w-32 items-center justify-center gap-2 rounded-full bg-accent px-6 text-[15px] font-semibold text-accent-text transition active:scale-[.97] disabled:opacity-50";
export const SIDE =
  "flex h-10 items-center gap-1.5 whitespace-nowrap rounded-full border border-border px-3 text-sm font-medium text-muted transition hover:text-text active:scale-[.97] disabled:opacity-40";

/** The buttons under a page you recite: the main one always in the middle, and at most one on each side. */
export function Bar({ side, end, children }: { side?: ReactNode; end?: ReactNode; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[1fr_auto_1fr] items-center gap-2.5">
      <div className="flex justify-end">{side}</div>
      {children}
      <div className="flex">{end}</div>
    </div>
  );
}

/** A round icon button (the bottom bar of Listen). */
export function RoundButton({
  label,
  onClick,
  disabled,
  active,
  children,
}: {
  label: string;
  onClick: () => void;
  disabled?: boolean;
  /** A toggle that's on. */
  active?: boolean;
  children: ReactNode;
}) {
  return (
    <button
      onClick={onClick}
      disabled={disabled}
      aria-label={label}
      aria-pressed={active}
      title={label}
      className={`flex h-10 w-10 items-center justify-center rounded-full border transition active:scale-95 disabled:opacity-30 ${active ? "border-accent bg-accent/15 text-accent" : "border-border text-muted hover:text-text"}`}
    >
      <svg
        viewBox="0 0 24 24"
        className="h-5 w-5"
        fill="none"
        stroke="currentColor"
        strokeWidth={2}
        strokeLinecap="round"
        strokeLinejoin="round"
        aria-hidden
      >
        {children}
      </svg>
    </button>
  );
}
