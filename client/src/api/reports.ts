// サーバーの ReportManager.Api/Reports/Report.cs の enum と同じ値
export type BillingInstruction =
	"NoBilling" | "WithEstimate" | "WithoutEstimate";

// サーバーの ReportManager.Api/Reports/ReportEndpoints.cs が受け付ける sort の値
export type ReportSortOrder = "newest" | "oldest";

// サーバーの ReportManager.Api/Reports/ReportResponse.cs と同じ形
export type ReportResponse = {
	id: number;
	facilityName: string;
	// "2026-12-16" の形
	workDate: string;
	// 0 は連番なし
	sequenceNumber: number;
	billingInstruction: BillingInstruction | null;
	note: string | null;
	amount: number | null;
	isUrgent: boolean;
	isBilled: boolean;
};

export async function fetchReports(options: {
	facility: string | null;
	sort: ReportSortOrder;
	signal?: AbortSignal;
}): Promise<ReportResponse[]> {
	const searchParameters = new URLSearchParams({ sort: options.sort });
	if (options.facility !== null) {
		searchParameters.set("facility", options.facility);
	}

	const response = await fetch(`/api/reports?${searchParameters}`, {
		signal: options.signal,
	});
	if (!response.ok) {
		throw new Error(`報告書の一覧を読み込めませんでした（${response.status}）`);
	}
	return response.json();
}

export async function fetchFacilities(signal?: AbortSignal): Promise<string[]> {
	const response = await fetch("/api/facilities", { signal });
	if (!response.ok) {
		throw new Error(`施設名の一覧を読み込めませんでした（${response.status}）`);
	}
	return response.json();
}

// サーバーの ReportManager.Api/Reports/ReportUploadResponse.cs の enum と同じ値
export type ReportUploadStatus = "Registered" | "Duplicate" | "Invalid";

// サーバーの ReportManager.Api/Reports/FileNameParser.cs の FileNameError と同じ値
export type FileNameError =
	| "InvalidExtension"
	| "InvalidPrefix"
	| "InvalidDateFormat"
	| "NonexistentDate"
	| "InvalidSequenceNumber"
	| "EmptyFacilityName"
	| "InvalidFacilityNameCharacter";

// サーバーの ReportManager.Api/Reports/ReportUploadResponse.cs と同じ形。
// 送ったファイルとの組み合わせは配列の位置で決める（fileName は表示に使うだけ）
export type ReportUploadResponse = {
	fileName: string;
	status: ReportUploadStatus;
	// Registered: 新しい報告書の ID / Duplicate: すでにある報告書の ID / Invalid: null
	reportId: number | null;
	// Invalid のときだけ理由が入る
	error: FileNameError | null;
};

// 状態コードを持たせるのは、画面が状態コードを見て利用者に出す文を選び（413 は大きすぎる）、文の中にも出すため。
// errorCode は ProblemDetails の error（同じ状態コードの中で理由を見分けるもの）。本文を読んだ関数だけが入れ、ほかは null。
// 値の候補を union の型にしないのは、本文を JSON として読んだだけの文字列で、型を付けても実行時に保証されないため。
// 利用者に出す文は画面が作るので、ここでは作らない
export class ApiResponseError extends Error {
	readonly status: number;
	readonly errorCode: string | null;

	constructor(status: number, errorCode: string | null = null) {
		super(`API の応答が失敗でした（${status}）`);
		this.name = "ApiResponseError";
		this.status = status;
		this.errorCode = errorCode;
	}
}

// サーバーの ReportEndpoints.FileNotFoundErrorCode と同じ値。行はあるのに Word ファイルが無いときの 404 に入る。
// 行が無いときの "ReportNotFound" は定数にしない。画面は 404 で FileNotFound でなければ行が無いとみなすため
export const fileNotFoundErrorCode = "FileNotFound";

// Content-Type を自分で付けないのは、multipart の境界の文字列をブラウザに付けさせるため
export async function uploadReports(
	files: File[],
): Promise<ReportUploadResponse[]> {
	const formData = new FormData();
	for (const file of files) {
		formData.append("files", file);
	}

	const response = await fetch("/api/reports", {
		method: "POST",
		body: formData,
	});
	if (!response.ok) {
		throw new ApiResponseError(response.status);
	}
	return response.json();
}

export async function replaceReportFile(
	reportId: number,
	file: File,
): Promise<ReportResponse> {
	const formData = new FormData();
	formData.append("file", file);

	const response = await fetch(`/api/reports/${reportId}/file`, {
		method: "PUT",
		body: formData,
	});
	if (!response.ok) {
		throw new ApiResponseError(response.status);
	}
	return response.json();
}

// サーバーの ReportManager.Api/Reports/ReportUpdateRequestParser.cs が受け付ける項目。
// 入れなかった項目は「変えない」、null は「消す」。至急・請求済みには「消す」が無い
export type ReportUpdateRequest = {
	billingInstruction?: BillingInstruction | null;
	note?: string | null;
	amount?: number | null;
	isUrgent?: boolean;
	isBilled?: boolean;
};

export type SaveOptions = {
	// true: 送った値で先に行を書き換えてから保存する（プルダウン・チェックボックス・金額）。
	// false: 返った1件が届くまで行を変えない（備考。ポップアップが閉じるまで一覧に出さない）
	isOptimistic: boolean;
};

// 返るのは変えたあとの1件。指示を変えたときにサーバーが消した備考・金額も反映されている。
// サーバーに届かないときの fetch の例外（TypeError）は包まずにそのまま出す。呼ぶ側が状態コードの有無で文を分けるため
export async function updateReport(
	reportId: number,
	changes: ReportUpdateRequest,
): Promise<ReportResponse> {
	const response = await fetch(`/api/reports/${reportId}`, {
		method: "PATCH",
		headers: { "Content-Type": "application/json" },
		body: JSON.stringify(changes),
	});
	if (!response.ok) {
		throw new ApiResponseError(response.status);
	}
	return response.json();
}

// fileName は応答の Content-Disposition から取った元のファイル名。取れなければ null（呼ぶ側で名前を決める）。
// <a href download> のリンクにしないのは、失敗したときも画面にとどまり、理由に合わせた文を出すため。
// リンクだと、404 のときの動きがブラウザごとに違い、画面を離れて JSON が出ることもある
export async function downloadReportFile(
	reportId: number,
): Promise<{ blob: Blob; fileName: string | null }> {
	const response = await fetch(`/api/reports/${reportId}/file`);
	if (!response.ok) {
		throw new ApiResponseError(
			response.status,
			await readProblemErrorCode(response),
		);
	}
	return {
		blob: await response.blob(),
		fileName: extractFileName(response.headers.get("Content-Disposition")),
	};
}

// 成功は 204（本文なし）
export async function deleteReport(reportId: number): Promise<void> {
	const response = await fetch(`/api/reports/${reportId}`, {
		method: "DELETE",
	});
	if (!response.ok) {
		throw new ApiResponseError(response.status);
	}
}

// 本文が JSON でない（中継サーバーが返した HTML など）ときや、error が文字列でないときは null
async function readProblemErrorCode(
	response: Response,
): Promise<string | null> {
	try {
		const problem: unknown = await response.json();
		if (
			typeof problem === "object" &&
			problem !== null &&
			"error" in problem &&
			typeof problem.error === "string"
		) {
			return problem.error;
		}
		return null;
	} catch {
		return null;
	}
}

// サーバーは日本語の名前を filename*=UTF-8''<パーセントで表した名前> で送るので、そちらを先に読む。
// filename=（ASCII の名前）は、日本語の部分が置き換えられているので、filename* が無いときだけ使う
function extractFileName(contentDisposition: string | null): string | null {
	if (contentDisposition === null) {
		return null;
	}

	const encodedFileName = /filename\*\s*=\s*UTF-8''([^;]+)/i.exec(
		contentDisposition,
	)?.[1];
	if (encodedFileName !== undefined) {
		try {
			return decodeURIComponent(encodedFileName.trim());
		} catch {
			// %E3 だけのような、UTF-8 として読めない並びのとき
			return null;
		}
	}

	const plainFileName = /filename\s*=\s*(?:"([^"]*)"|([^;]+))/i.exec(
		contentDisposition,
	);
	const fileName = (plainFileName?.[1] ?? plainFileName?.[2])?.trim();
	return fileName === undefined || fileName === "" ? null : fileName;
}
