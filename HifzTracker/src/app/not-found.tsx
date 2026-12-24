"use client";
import Link from "next/link";
import { t } from "@/i18n";
import { useLang } from "@/i18n/react";
import { Button, Card } from "@/components/ui";

/** An address that isn't a page of the app. */
export default function NotFound() {
  useLang();
  return (
    <Card className="space-y-3">
      <h1 className="text-xl font-semibold">{t("This page doesn't exist")}</h1>
      <p className="text-sm text-muted">{t("The link may be old or misspelled. Your plan and progress are where you left them.")}</p>
      <Link href="/" className="inline-block">
        <Button variant="primary">{t("Go to Today")}</Button>
      </Link>
    </Card>
  );
}
