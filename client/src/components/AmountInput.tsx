import { useEffect, useState } from "react";

// 入力欄の初めの文字列を、区切った形（12,000）にする。触らずに離れても , は読むときに取り除くので、同じ値として扱われ保存は走らない
const amountFormat = new Intl.NumberFormat("ja-JP");

// サーバーの金額の列（int）に入る最大値
const maxAmount = 2147483647;

type ParsedAmount =
	{ isValid: true; amount: number | null } | { isValid: false };

// 1文字ごとに保存せず、入力欄から離れたとき（Enter を含む）に、値が変わっていれば保存する。
// 1文字ごとだと、「12000」を打つ間に途中の値が何度も保存され、途中の失敗で入力中の値が戻るため。
// 保存の成功・失敗や、もう1人の変更で amount が変わったら、入力欄の文字列を新しい金額に合わせる。
// 親が key を変えて作り直す形にしないのは、欄に入った直後に変わると、カーソルが外れるため
export function AmountInput({
	amount,
	isDisabled,
	label,
	onAmountCommitted,
	onInvalidAmountEntered,
	onFocused,
	onBlurred,
}: {
	amount: number | null;
	isDisabled: boolean;
	label: string;
	onAmountCommitted: (amount: number | null) => void;
	onInvalidAmountEntered: () => void;
	onFocused: () => void;
	onBlurred: () => void;
}) {
	const [amountText, setAmountText] = useState(() => toAmountText(amount));
	const [previousAmount, setPreviousAmount] = useState(amount);
	// useEffect で合わせないのは、前の金額が一瞬表示されるため
	if (amount !== previousAmount) {
		setPreviousAmount(amount);
		setAmountText(toAmountText(amount));
	}

	// カーソルがあるまま欄が消える（行が消える・指示が変わって金額が書けなくなる）と onBlur が届かないので、消えるときにも離れたことを知らせる。
	// 知らせないと書いている途中とみなされ続け、一覧の自動の読み直しが止まったままになる
	// biome-ignore lint/correctness/useExhaustiveDependencies: onBlurred は親の描画のたびに作り直されるので、依存に入れると、カーソルを入れた直後の描画で離れたことになる。中身は行の ID と state の setter だけで変わらないので、初めのものを使い続けてよい
	useEffect(() => {
		return () => onBlurred();
	}, []);

	function commitAmount() {
		const parsedAmount = parseAmountText(amountText);
		if (!parsedAmount.isValid) {
			setAmountText(toAmountText(amount));
			onInvalidAmountEntered();
			return;
		}
		if (parsedAmount.amount === amount) {
			// 「12000」と打ち直しただけのときも、表示を区切った形にそろえる
			setAmountText(toAmountText(amount));
			return;
		}
		onAmountCommitted(parsedAmount.amount);
	}

	return (
		// type="number" にしないのは、ブラウザによって e や - を受け付け、全角の数字を受け付けないなど動きが違うため
		<input
			type="text"
			inputMode="numeric"
			className="report-table__amount-input"
			aria-label={label}
			value={amountText}
			disabled={isDisabled}
			onChange={(event) => setAmountText(event.target.value)}
			onFocus={onFocused}
			onBlur={() => {
				commitAmount();
				onBlurred();
			}}
			onKeyDown={(event) => {
				// Enter で直接保存せず入力欄から離す。保存の入口を onBlur の1つにして、Enter と離れたときの2回保存しないため
				if (event.key === "Enter") {
					event.currentTarget.blur();
				}
			}}
		/>
	);
}

function toAmountText(amount: number | null): string {
	return amount === null ? "" : amountFormat.format(amount);
}

// 日本語入力のまま打った「１２,０００」でも保存できるよう、全角の数字を半角にし、区切りの , ，を取り除いてから読む
function parseAmountText(amountText: string): ParsedAmount {
	const normalizedText = amountText
		.trim()
		.replace(/[０-９]/g, (digit) =>
			String.fromCharCode(digit.charCodeAt(0) - 0xfee0),
		)
		.replace(/[,，]/g, "");
	if (normalizedText === "") {
		return { isValid: true, amount: null };
	}
	if (!/^\d+$/.test(normalizedText)) {
		return { isValid: false };
	}
	const amount = Number(normalizedText);
	return amount <= maxAmount ? { isValid: true, amount } : { isValid: false };
}
