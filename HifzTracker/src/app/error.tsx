"use client";
import { useEffect } from "react";
import { t } from "@/i18n";
import { useLang } from "@/i18n/react";
import { Rich } from "@/components/Language";
import { Button, Card } from "@/components/ui";

/** Something broke on a page: say so in your own language, with a way on. */
export default function PageError({ error }: { error: unknown }) {
  useLang();
  useEffect(() => console.error(error), [error]);
  return (
    <Card className="space-y-3">
      <h1 className="text-xl font-semibold">{t("Something went wrong")}</h1>
      <p className="text-sm text-muted">
        <Rich text={t("Your plan and progress are still saved. If it happens again, [contact us](/contact/) and say what you did just before.")} />
      </p>
      <Button variant="primary" onClick={() => location.reload()}>
        {t("Try again")}
      </Button>
    </Card>
  );
}
