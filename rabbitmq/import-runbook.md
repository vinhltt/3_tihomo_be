# Runbook: ghi import từ hàng đợi

CoreFinance đọc queue `transaction-data`. Khi công tắc `ImportPersistence__Enabled` bật, message có đủ `OwnerId`, `AccountId`, `BatchId` được ghi trọn lô thành giao dịch. Message không ghi được vào queue `transaction-data_error` kèm mã lỗi.

**Trước lần deploy hạ tầng kế tiếp**, kiểm môi trường đã qua [Chuyển đổi lần đầu](#chuyển-đổi-lần-đầu) chưa.

Các lệnh broker dưới đây đã chạy thử trên image `rabbitmq:4-management` (RabbitMQ 4.4.2). Bản khác thì thử trên broker thử trước.

## Chuẩn bị

Compose của môi trường đã deploy (`docker-compose.infras.yml`) không mở cổng 5672 và 15672 ra host, và image không có `curl`. Vì vậy mọi lệnh chạy trong container, từ thư mục deploy (`<DEPLOY_PATH>/deploy_<branch>`); thêm `sudo` nếu host cần:

```bash
ids() {
  MQ=$(docker compose -f docker-compose.infras.yml ps -q rabbitmq)
  API=$(docker compose -f docker-compose.services.yml ps -q corefinance-api)
  EXCEL=$(docker compose -f docker-compose.services.yml ps -q excel-api)
}
ids
QUEUE=transaction-data
docker exec "$MQ" rabbitmqctl version
```

**Gọi lại `ids` sau mỗi lần deploy hoặc tạo lại container**: ID cũ trỏ vào container đã bị xóa.

Dán hàm này vào cùng shell. Nó không cần mật khẩu và không in nội dung dòng. `list` trả mọi message về đúng chỗ cũ; `resend` và `delete` chỉ đụng một message có ID đó. `resend` chỉ xóa bản trong hàng lỗi sau khi broker xác nhận đã nhận bản mới.

```bash
mq() { # mq list | mq resend <ID> | mq delete <ID>
  docker exec "$MQ" rabbitmqctl -q eval "$(cat <<ERL
Action = "$1", Wanted = "$2", Queue = <<"$QUEUE">>, ErrorQueue = <<"${QUEUE}_error">>,
{ok, Params} = amqp_uri:parse("amqp:///%2F"),
{ok, Connection} = amqp_connection:start(Params),
{ok, Channel} = amqp_connection:open_channel(Connection),
Header = fun(Name, Headers) ->
  case lists:keyfind(Name, 1, Headers) of {_, _, Value} -> Value; false -> <<"-">> end end,
% Read with a pattern, so that it also works on a body that is not valid JSON.
Id = fun(Name, Body) ->
  case re:run(Body, ["\"", Name, "\"[^\"]*\"([0-9a-f-]{36})\""], [caseless, {capture, [1], binary}]) of
    {match, [Value]} -> Value; nomatch -> <<"-">> end end,
Get = fun(Name, Map) -> proplists:get_value(Name, [{string:lowercase(Key), Value} || {Key, Value} <- maps:to_list(Map)]) end,
Positive = fun(Value) ->
  Text = if is_binary(Value) -> Value; true -> io_lib:format("~w", [Value]) end,
  re:run(Text, "^[0-9.]*[1-9]") =/= nomatch end,
Rows = fun(Body) ->
  try
    All = Get(<<"transactiondata">>, Get(<<"message">>, rabbit_json:decode(Body))),
    Paid = [Row || Row <- All, Positive(Get(<<"revenueamount">>, Row)) orelse Positive(Get(<<"spentamount">>, Row))],
    io_lib:format("rows=~b amounts=~b", [length(All), length(Paid)])
  catch _:_ -> "rows=? amounts=?" end end,
Loop = fun Next(Read, Changed) ->
  case amqp_channel:call(Channel, {'basic.get', 0, ErrorQueue, false}) of
    {'basic.get_empty', _} -> {Read, Changed};
    {{'basic.get_ok', Tag, _, _, _, _}, {amqp_msg, Props, Body} = Message} ->
      Hash = string:slice(binary_to_list(binary:encode_hex(crypto:hash(md5, Body), lowercase)), 0, 12),
      case {Action, Hash =:= Wanted andalso Changed =:= 0} of
        {"list", _} ->
          Headers = case element(4, Props) of undefined -> []; Found -> Found end,
          io:format("~s  ~s  ~s~n    correlation=~s run=~s~n    owner=~s account=~s batch=~s~n    ~s~n",
            [Hash, Header(<<"MT-Fault-Timestamp">>, Headers), Header(<<"MT-Fault-Message">>, Headers),
             Id("correlationId", Body), Id("runId", Body), Id("ownerId", Body), Id("accountId", Body), Id("batchId", Body), Rows(Body)]),
          Next(Read + 1, Changed);
        {"resend", true} ->
          {'queue.declare_ok', _, _, _} = amqp_channel:call(Channel, {'queue.declare', 0, Queue, true, false, false, false, false, []}),
          ok = amqp_channel:call(Channel, {'basic.publish', 0, <<>>, Queue, true, false}, Message),
          true = amqp_channel:wait_for_confirms(Channel, 10),
          amqp_channel:call(Channel, {'basic.ack', Tag, false}),
          Next(Read + 1, 1);
        {"delete", true} -> amqp_channel:call(Channel, {'basic.ack', Tag, false}), Next(Read + 1, 1);
        _ -> Next(Read + 1, Changed)
      end
  end end,
try
  amqp_channel:call(Channel, {'confirm.select', false}),
  {Total, Done} = Loop(0, 0),
  io:format("~s: ~b read, ~b changed~n", [Action, Total, Done])
after amqp_connection:close(Connection) end, ok.
ERL
)"
}
```

## Điều kiện bật

1. Bản có phase 01 của thm-34 đã deploy (endpoint gửi message thử trả 404 ngoài Development).
2. Bên gửi gửi đủ `OwnerId`, `AccountId`, `BatchId` và `RevenueAmount` hoặc `SpentAmount` từng dòng, lấy `OwnerId` từ danh tính đã xác thực, giữ nguyên `BatchId` khi chạy lại cùng phần của cùng file. Mỗi message có từ 1 tới 500 dòng của một account. Khi chia file, bên gửi cắt ở ranh giới ngày (UTC+7), trừ khi riêng một ngày có hơn 500 dòng.
3. Cả CoreFinance và ExcelApi không chạy Development. Compose mặc định `Development` khi thiếu biến; workflow deploy đặt `Docker`, nên phải thấy `Docker` hai lần:

   ```bash
   for c in "$API" "$EXCEL"; do docker exec "$c" printenv ASPNETCORE_ENVIRONMENT; done
   ```

4. Mật khẩu broker không còn là giá trị cũ từng nằm trong code. Kiểm bằng cách gõ giá trị cũ khi được hỏi; phải thấy `invalid credentials`:

   ```bash
   read -rs OLD; printf %s "$OLD" | docker exec -i "$MQ" rabbitmqctl authenticate_user tihomo; unset OLD
   ```

   Nếu ra `Success` thì làm theo mục "Đổi mật khẩu RabbitMQ" trong `docs/GITHUB_SECRETS_SETUP.md` ở repo gốc: đổi secret `RABBITMQ_PASSWORD` của môi trường, rồi deploy mọi API. Deploy API đặt mật khẩu `tihomo` trên broker theo secret, nên không đổi tay trên broker; chưa deploy API thì broker vẫn giữ mật khẩu cũ. Xong thì gọi `ids` và chạy lại lệnh kiểm với giá trị cũ, phải thấy `invalid credentials`. Không cần deploy hạ tầng; message trong queue còn nguyên.

5. PostgreSQL còn đủ kết nối. CoreFinance ghi tối đa 64 lô cùng lúc, mỗi lô một kết nối, chung pool với HTTP (Npgsql mặc định 100). Xem `SHOW max_connections;` và trừ phần các service khác đang dùng. Connection string đặt `Maximum Pool Size` nhỏ thì lô phải chờ và thử lại, còn HTTP có thể trả 500 lúc hàng đợi dồn.

## Bật

1. Có đồng ý của user.
2. Kiểm một message đủ trường khi công tắc còn tắt. Tạo queue tạm nhận bản sao:

   ```bash
   docker exec "$MQ" sh -c 'export RABBITMQADMIN_USERNAME="$RABBITMQ_DEFAULT_USER" RABBITMQADMIN_PASSWORD="$RABBITMQ_DEFAULT_PASS"
   rabbitmqadmin queues declare --name import-check_error --type classic --durable true --auto-delete false
   rabbitmqadmin bindings declare --source CoreFinance.Contracts.Messages:UploadTransactionDataMessage --destination-type queue --destination import-check_error --routing-key ""'
   ```

   (Lệnh này dùng mật khẩu trong biến môi trường của container; báo `Not_Authorized` (401) thì mật khẩu đã đổi trên broker, còn biến môi trường của container giữ mật khẩu cũ tới lần deploy hạ tầng sau. Trên môi trường đã [chuyển đổi](#chuyển-đổi-lần-đầu), deploy hạ tầng rồi deploy lại API là hết, message vẫn còn.) Cho bên gửi gửi một sao kê nhỏ rồi xem. `owner`, `account`, `batch` phải có giá trị, `amounts` (số dòng có ít nhất một số tiền lớn hơn 0) phải bằng `rows`. Xong thì xóa queue tạm vì nó giữ dữ liệu tài chính:

   ```bash
   QUEUE=import-check mq list
   docker exec "$MQ" rabbitmqctl delete_queue import-check_error
   ```

3. Đặt công tắc cho riêng môi trường này. `docker-compose.services.yml` dùng chung cho mọi môi trường, nên không ghi giá trị bật vào đó. Làm một lần, bằng PR ở repo gốc, thêm hai dòng; PR này tự nó không bật ở đâu cả:

   - `docker-compose.services.yml`, trong `environment` của `corefinance-api`:

     ```yaml
     - ImportPersistence__Enabled=${IMPORT_PERSISTENCE_ENABLED:-false}
     ```

   - `.github/workflows/deploy-backend-apis.yml`, trong khối `cat > .env` của bước `Generate backend .env file`. Không thêm dấu nháy: bước deploy export nguyên cả dấu nháy vào giá trị.

     ```text
     IMPORT_PERSISTENCE_ENABLED=${{ vars.IMPORT_PERSISTENCE_ENABLED }}
     ```

   Khi PR đã vào nhánh của môi trường, đặt biến **của GitHub environment** (`development`, `staging` hoặc `production`). Không đặt biến này ở mức repository vì nó áp cho mọi môi trường. Chạy trong repo gốc:

   ```bash
   gh variable set IMPORT_PERSISTENCE_ENABLED --env <environment> --body true
   gh variable list | grep IMPORT_PERSISTENCE_ENABLED   # phải không có kết quả
   ```

   Chạy workflow `deploy-backend-apis.yml` cho môi trường đó. Công tắc chỉ được đọc lúc khởi động. Kiểm trên host, phải thấy đúng `true`:

   ```bash
   ids; docker exec "$API" printenv ImportPersistence__Enabled
   ```

   Chỉ `true` và `false` hợp lệ. Giá trị khác, như `yes` hoặc `1`, làm cả CoreFinance không khởi động được, kể cả HTTP. Message nằm lại trong `transaction-data`, không vào hàng lỗi.

   Dấu hiệu: lệnh trên báo `is restarting` hoặc in ra giá trị sai. Workflow vẫn có thể báo thành công. Xem log, phải thấy tên khóa `ImportPersistence:Enabled` (chính là `ImportPersistence__Enabled`):

   ```bash
   docker compose -f docker-compose.services.yml logs --tail 50 corefinance-api
   ```

   Cách sửa: chạy lại `gh variable set` ở trên với `true` hoặc `false`, rồi chạy lại workflow. Message đang chờ được xử lý theo giá trị mới: với `false`, chúng bị lấy khỏi queue và chỉ được đếm, không được ghi.

4. Gửi một sao kê nhỏ. Message đã gửi ở bước 2 chưa được ghi, nên gửi lại nó với cùng `BatchId` là được.
5. So với sao kê, trên database CoreFinance, rồi so số dư trên màn hình account (tính lại sau khoảng 10 giây):

   ```sql
   SELECT r.created_at, r.account_id, count(*), sum(t.revenue_amount), sum(t.spent_amount)
   FROM idempotency_records r JOIN transactions t ON t.id = ANY (r.transaction_ids)
   WHERE r.source = 1 AND r.idempotency_key = '<BatchId>'
   GROUP BY r.id;
   ```

6. Theo dõi hàng đợi và hàng lỗi. Các cột: tên, chờ, đang xử lý, số consumer. `transaction-data` phải có 1 consumer. `transaction-data_error` chỉ xuất hiện sau lỗi đầu tiên:

   ```bash
   docker exec "$MQ" rabbitmqctl -q list_queues name messages_ready messages_unacknowledged consumers | grep transaction-data
   docker logs --since 1h "$API" 2>&1 | grep 'Import batch'
   ```

## Tắt (lùi)

Công tắc áp cho lúc message được xử lý, không phải lúc gửi. **Khi tắt, message đủ trường vẫn bị lấy khỏi queue, chỉ được đếm, không ghi và không vào hàng lỗi.** Chỉ `batchId: null` trong kết quả cho biết lô chưa được ghi; `success` có thể là `true` hoặc `false` (`false` khi có dòng `Amount` bằng 0, thiếu mô tả hoặc thiếu ngày). Khi đó `errors` có mô tả giao dịch, đừng chép vào log hay ticket.

1. Dừng bên gửi.
2. Chờ `transaction-data` về 0 ở cả hai cột chờ và đang xử lý. Message đang thử lại lúc API dừng sẽ quay về queue và cũng chỉ được đếm nếu lần khởi động sau công tắc đã tắt.
3. Đặt biến về `false` rồi deploy và kiểm như lúc bật, phải thấy `false`. Môi trường khác không đổi. Đừng xóa biến: khi đó giá trị ở mức repository, nếu có, sẽ được dùng.

   ```bash
   gh variable set IMPORT_PERSISTENCE_ENABLED --env <environment> --body false
   ```

   Cần gấp thì vẫn đặt biến như trên (lần deploy sau ghi đè `.env`), rồi sửa `.env` trong thư mục deploy thay vì chờ workflow:

   ```bash
   sed -i 's/^IMPORT_PERSISTENCE_ENABLED=.*/IMPORT_PERSISTENCE_ENABLED=false/' .env
   grep -x 'IMPORT_PERSISTENCE_ENABLED=false' .env &&
     docker compose -f docker-compose.services.yml up -d --no-deps --force-recreate corefinance-api
   ids; docker exec "$API" printenv ImportPersistence__Enabled
   ```

   `grep` không in gì nghĩa là `.env` do workflow hạ tầng hoặc frontend ghi, thiếu cả connection string. Đừng tạo lại API bằng file đó; chạy `deploy-backend-apis.yml`.

Cần dừng ghi ngay mà không mất message thì dừng cả API (`docker compose -f docker-compose.services.yml stop corefinance-api`): message nằm lại trong queue, nhưng HTTP của CoreFinance cũng dừng.

Giao dịch đã ghi giữ nguyên. Lô chỉ được đếm lúc tắt không để lại dấu, nên bên gửi gửi lại với cùng `BatchId` sau khi bật là được ghi.

Deploy khi queue còn message: queue, exchange và tham số không đổi nên không phải xóa gì. Message chờ được xử lý theo công tắc của bản mới.

## Hàng lỗi

### Xem

```bash
mq list
```

```text
fa8330ffcfe3  2026-12-31T07:46:10.8391694Z  transaction_before_init_date rows [0, 1]
    correlation=4722f63d-… run=9488a3d3-…
    owner=11111111-… account=22222222-… batch=33333333-…
    rows=2 amounts=2
list: 1 read, 0 changed
```

Dòng đầu là ID, header `MT-Fault-Timestamp` và header `MT-Fault-Message` (mã lỗi và vị trí dòng tính từ 0, hoặc câu báo lỗi đọc message). `rows=?` nghĩa là nội dung không phải JSON hợp lệ. `NOT_FOUND - no queue` nghĩa là chưa từng có lỗi. Các header khác (`MT-Fault-ExceptionType`, `MT-Fault-StackTrace`, `MT-Fault-ConsumerType`, `MT-Fault-InputAddress`) không chứa nội dung dòng. Muốn xem mọi header thì dùng `rabbitmqadmin get messages --queue transaction-data_error --ack-mode ack_requeue_true` như ở bước 2 của phần Bật, nhưng lệnh đó in cả nội dung sao kê; không dùng `ack_requeue_false` vì nó xóa message.

| Mã | Nguyên nhân | Việc cần làm |
|---|---|---|
| `invalid_request` | Thiếu trường, 0 hoặc hơn 500 dòng, dòng sai | Bên gửi sửa và gửi message mới, dùng lại `BatchId` được; xóa message lỗi |
| `account_not_found` | Account không có, đã xóa hoặc của owner khác | Sửa account rồi gửi lại, hoặc bên gửi sửa `AccountId` và xóa message lỗi |
| `transaction_before_init_date` | Dòng trước ngày khởi tạo của account | Sửa ngày khởi tạo rồi gửi lại, hoặc bên gửi bỏ các dòng đó và xóa message lỗi. Sửa ngày bị từ chối 409 `account_has_locked_transactions` nghĩa là account còn dòng đã khóa số dư: ghi lại dòng khóa cuối cùng, mở khóa **toàn bộ** (bước 2 và 3 của [Mở khóa số dư rồi gửi lại](#mở-khóa-số-dư-rồi-gửi-lại)), sửa ngày, gửi lại, rồi khóa lại như bước 5. Chỉ dời mốc khóa về trước thì vẫn bị 409 |
| `idempotency_key_reused` | `BatchId` đã ghi với nội dung hoặc account khác | Gửi lại không giúp gì. Xóa; muốn nhập thật thì tải lên như file mới |
| `transaction_balance_locked` | Dòng nằm trong đoạn đã khóa số dư | [Mở khóa số dư rồi gửi lại](#mở-khóa-số-dư-rồi-gửi-lại), hoặc bên gửi bỏ các dòng đó và xóa message lỗi. Không có vị trí dòng khi trigger của database từ chối: tự so ngày của lô với mốc khóa |
| `account_busy` | Thao tác khác giữ account qua cả 6 lần thử (không phải khóa số dư) | Gửi lại |
| Câu tiếng Anh thay vì mã, ví dụ `The JSON value is not in a supported DateTime format.`, `Expected String, Number or Null, found: String`, `… LineNumber: 0 \| BytePositionInLine: 511.` | Không đọc được message: JSON hỏng, hoặc ngày, số tiền, GUID sai định dạng. Không được thử lại và **bên gửi không nhận kết quả nào** | Gửi lại không giúp gì. Báo bên gửi theo `correlation` để sửa định dạng và gửi message mới, dùng lại `BatchId` được; xóa message lỗi |
| `persistence_error` | Mất kết nối database hoặc broker, hoặc database từ chối ghi | Tìm `ErrorType` trong log theo `correlation`. Hết sự cố kết nối thì gửi lại; lỗi khác phải sửa trước |

### Gửi lại một message

Kiểm công tắc đang bật trước: gửi lại lúc tắt thì message bị đếm rồi mất.

```bash
mq resend <ID>
mq list
```

Phải thấy `1 changed`. Thành công thì message không quay lại hàng lỗi và bên gửi nhận kết quả mới. Chưa sửa đúng thì nó quay lại với cùng ID và thời điểm mới.

Gửi lại lần hai an toàn: ID không còn thì lệnh báo `0 changed`; nếu có bản sao khác cùng `BatchId` và cùng nội dung thì kết quả vẫn là thành công với số dòng cũ, không ghi thêm giao dịch.

### Mở khóa số dư rồi gửi lại

Mở khóa làm các dòng sau mốc mới sửa được và số dư của chúng được tính lại khi lô vào, nên kết quả đối chiếu của đoạn đó không còn được bảo vệ. Cần chủ account đồng ý và dùng token của họ. Chưa có màn hình; gọi API qua gateway:

1. Tìm mốc mới: dòng đang khóa cuối cùng trước ngày sớm nhất (UTC+7) của lô. Không có dòng nào thì phải mở toàn bộ.

   ```sql
   SELECT id, transaction_date FROM transactions
   WHERE account_id = '<AccountId>' AND is_balance_locked AND is_deleted IS NULL
     AND transaction_date < timestamp '<yyyy-MM-dd>' - interval '7 hours'
   ORDER BY transaction_date DESC, no IS NULL DESC, coalesce(no, 0) DESC, id DESC LIMIT 1;
   ```

2. Dời mốc về dòng đó. Muốn mở toàn bộ thì bỏ hẳn dòng `--data-urlencode`:

   ```bash
   GATEWAY=<URL gateway>; ACCOUNT=<AccountId>; MARKER=<id ở bước 1>
   read -rs TOKEN
   call() { printf 'Authorization: Bearer %s' "$TOKEN" | curl -sS -w '\n%{http_code}\n' -H @- "$@"; }
   call -X POST \
     --data-urlencode "transactionId=$MARKER" \
     "$GATEWAY/api/core-finance/account/$ACCOUNT/unlock-balance"
   ```

   **Gõ đúng `transactionId` và gửi trong form.** Bản chưa có commit `f8a8abc` của thm-30 hiểu tên sai, JSON gửi kèm content type của form, hoặc giá trị đặt trên query string là "mở toàn bộ" và vẫn trả 200. Bản có commit đó trả 400.

3. Phải thấy 200 và `lastLockedTransactionId` đúng bằng `$MARKER` (không có trường này là đã mở toàn bộ). Lỡ mở quá thì khóa lại như bước 5 trước khi làm tiếp.
4. `mq resend <ID>`. Lô bị từ chối không giữ `BatchId`, nên gửi lại cùng `BatchId` là được ghi. Lô đã ghi rồi mới bị khóa thì không cần mở: gửi lại vẫn nhận kết quả thành công cũ.
5. Chờ số dư tính xong, đối chiếu rồi khóa lại tới dòng cần khóa. Đọc `version` của dòng đó ngay trước khi khóa, vì tính lại số dư làm nó đổi:

   ```bash
   LOCK_TO=<TransactionId>
   call "$GATEWAY/api/core-finance/transaction/$LOCK_TO"
   call -X POST --data-urlencode "version=<version>" \
     "$GATEWAY/api/core-finance/account/$ACCOUNT/lock-balance/$LOCK_TO"
   ```

   409 `balance_lock_mismatch` là lệch số sao kê. 409 `balance_lock_pending` là số dư chưa tính xong; xem trạng thái tính lại:

   ```bash
   call "$GATEWAY/api/core-finance/account/$ACCOUNT/balance-status"
   ```

   - `Pending`: chờ. Bình thường xong sau khoảng 10 giây; khi lỗi, CoreFinance tự thử lại trong khoảng 5 phút rồi chuyển sang `Error`. `Pending` mãi là job tính lại đang tắt hoặc không chạy.
   - `UpToDate`: đọc lại `version` rồi khóa lại.
   - `Error`: chờ không giúp gì, nó không tự chạy lại. Tìm nguyên nhân trong log và sửa, rồi yêu cầu tính lại (phải thấy 202), chờ `UpToDate` và khóa lại:

     ```bash
     docker logs "$API" 2>&1 | grep "Balance recalculation.*$ACCOUNT"
     call -X POST "$GATEWAY/api/core-finance/account/$ACCOUNT/recalculate-balance/$LOCK_TO"
     ```

   Các lệnh này cần token của chủ account; không có thì nhờ họ gọi. Xong thì `unset TOKEN`.

### Xóa

Không lấy lại được. Xóa từng message đã xem:

```bash
mq delete <ID>
```

Xóa cả hàng lỗi thì mất luôn message lỗi vừa vào sau lần xem cuối. Chỉ làm khi đã dừng bên gửi và `transaction-data` về 0 ở cả hai cột chờ và đang xử lý. Xem lại ngay trước khi xóa:

```bash
docker exec "$MQ" rabbitmqctl -q list_queues name messages_ready messages_unacknowledged | grep transaction-data
mq list
```

Mọi message trong danh sách đều xóa được thì mới chạy:

```bash
docker exec "$MQ" rabbitmqctl purge_queue transaction-data_error
```

Message lỗi giữ nguyên dữ liệu tài chính và không tự hết hạn. Xử lý xong thì xóa.

## Chuyển đổi lần đầu

Làm một lần cho mỗi môi trường, **trước lần deploy hạ tầng đầu tiên có dòng `hostname: rabbitmq`** trong `docker-compose.infras.yml`. Riêng lần đó broker mới khởi động trống: message còn lại, queue và user tạo tay đều không sang theo. Từ lần sau chúng được giữ. Môi trường từng chuyển đổi rồi quay lại bản cũ thì đọc thêm đoạn "Chuyển đổi lại" ở cuối phần này.

"Deploy hạ tầng" là chạy `deploy-infrastructure-services.yml`, hoặc `deploy-orchestrator.yml` với `full-system`, `infrastructure-only`, hoặc `specific-services` có tên một service hạ tầng (`redis`, `rabbitmq`, `prometheus`, `grafana`, `loki`, `tempo`, `mailhog`, `nginx`).

Làm phần [Chuẩn bị](#chuẩn-bị), rồi dán thêm hàm này. Nó xem mọi queue của mọi vhost, cả hai cột chờ và đang xử lý, và không in nội dung message:

```bash
check_zero() {
  docker exec "$MQ" rabbitmqctl -q eval '
All = [{rabbit_misc:rs(amqqueue:get_name(Q)), [N || {_, N} <- rabbit_amqqueue:info(Q, [messages_ready, messages_unacknowledged])]} || Q <- rabbit_amqqueue:list()],
Left = [Row || {_, Counts} = Row <- All, Counts =/= [0, 0]],
[io:format("~s: [ready,unacknowledged] = ~w~n", [Name, Counts]) || {Name, Counts} <- Left],
io:format("~s (~b queues)~n", [if All =/= [], Left =:= [] -> "ALL ZERO"; true -> "NOT ZERO" end, length(All)]).'
}
```

Chỉ `ALL ZERO` là đi tiếp. `NOT ZERO`, báo lỗi hoặc không in gì đều là chưa được deploy.

1. Kiểm môi trường đã chuyển chưa:

   ```bash
   ids; docker exec "$MQ" rabbitmqctl -q eval 'node().'
   ```

   - `rabbit@rabbitmq`: đã chuyển. Bỏ qua cả phần này.
   - `rabbit@` và 12 ký tự hex: chưa chuyển. Làm tiếp.
   - Kết quả khác hoặc báo lỗi: dừng, đừng deploy hạ tầng.

2. Dừng bên gửi. Báo các nguồn ngoài ngừng gửi, rồi dừng ExcelApi và xem ai còn nối tới broker:

   ```bash
   docker compose -f docker-compose.services.yml stop excel-api
   docker inspect -f '{{.Name}} {{range .NetworkSettings.Networks}}{{.IPAddress}} {{end}}' "$API"
   docker exec "$MQ" rabbitmqctl -q list_connections user peer_host state
   ```

   Mọi dòng kết nối phải có `peer_host` là IP của CoreFinance vừa in. Có IP khác thì tìm và dừng nguồn đó trước. Không có dòng nào thì CoreFinance chưa nối tới broker: sửa trước, vì không ai xử lý queue.

3. Chờ CoreFinance xử lý hết, chạy lại lệnh này cho tới khi thấy `ALL ZERO`:

   ```bash
   check_zero
   ```

   - Còn `transaction-data`: chờ. Mỗi message có thể mất vài phút vì được thử lại.
   - Còn `transaction-data_error`: xem bằng `mq list`, rồi `mq resend <ID>` hoặc `mq delete <ID>` từng message theo bảng ở [Hàng lỗi](#hàng-lỗi).
   - Còn queue khác: tìm hiểu message đó của ai. Chắc chắn không cần thì xóa, không lấy lại được: `docker exec "$MQ" rabbitmqctl purge_queue <tên>` (thêm `-p <vhost>` nếu vhost không phải `/`).

   Công tắc ghi đang tắt thì CoreFinance chỉ đếm message rồi bỏ ([Tắt](#tắt-lùi)). Khi đó đừng `mq resend`: ghi lại `batch`, xóa, và để bên gửi gửi lại cùng `BatchId` sau khi bật.

4. Ghi lại những gì tạo tay, vì broker mới chỉ có `tihomo` và những gì API tự tạo. Hàm này bỏ qua queue, exchange và binding của API, và không in mật khẩu hay nội dung message:

   ```bash
   extras() {
     docker exec "$MQ" rabbitmqctl -q list_users --no-table-headers | sed 's/^/user\t/'
     docker exec "$MQ" rabbitmqctl -q list_vhosts --no-table-headers name | while IFS= read -r V; do
       row() { while IFS= read -r L; do printf '%s\t%s\t%s\n' "$1" "$V" "$L"; done; }
       printf 'vhost\t%s\n' "$V"
       docker exec "$MQ" rabbitmqctl -q list_permissions -p "$V" --no-table-headers | row permission
       docker exec "$MQ" rabbitmqctl -q list_exchanges -p "$V" --no-table-headers name type durable auto_delete internal arguments | row exchange
       docker exec "$MQ" rabbitmqctl -q list_queues -p "$V" --no-table-headers name type durable auto_delete arguments | row queue
       docker exec "$MQ" rabbitmqctl -q list_bindings -p "$V" --no-table-headers source_name destination_kind destination_name routing_key arguments | row binding
       docker exec "$MQ" rabbitmqctl -q list_policies -p "$V" --no-table-headers | sed 's/^/policy\t/'
     done | awk -F'\t' '
       function api(n) { return $2 == "/" && n ~ /^(transaction-(data|batch)(_error|_skipped)?$|(CoreFinance|ExcelApi|MassTransit)[.:])/ }
       $1 != "vhost" && $3 == "" { next }
       $1 == "exchange" && ($3 ~ /^amq\./ || $5 == "false" || api($3)) { next }
       $1 == "queue" && ($5 == "false" || api($3)) { next }
       $1 == "binding" && api($3) && api($5) { next }
       { print }'
   }
   extras | sort | tee ~/rabbitmq-extras.txt
   ```

   Chỉ thấy đúng ba dòng này thì sang bước 5, và ở bước 8 cũng không phải tạo gì:

   ```text
   permission  /  tihomo  .*  .*  .*
   user  tihomo  [administrator]
   vhost  /
   ```

   Thiếu một trong ba dòng, hoặc có dòng `Error`: lệnh chưa chạy đúng, đừng đi tiếp. Có thêm dòng khác thì giữ file `~/rabbitmq-extras.txt` cho bước 8, và chuẩn bị mật khẩu của từng user vì broker không cho xem lại. Các cột sau tên loại:

   - `user`: tên, tag.
   - `permission`: vhost, user, configure, write, read.
   - `exchange`: vhost, tên, loại, durable, auto-delete, internal, tham số.
   - `queue`: vhost, tên, loại, durable, auto-delete, tham số.
   - `binding`: vhost, exchange nguồn, loại đích, đích, routing key, tham số.
   - `policy`: vhost, tên, mẫu, áp cho, định nghĩa, độ ưu tiên.

   Hàm không xem quyền theo topic, operator policy, giới hạn và metadata của vhost, giới hạn của user. Đã từng đặt tay thứ nào thì ghi riêng thứ đó.

5. Không phải khớp mật khẩu `tihomo`. Sau chuyển đổi, nó là giá trị trong secret `RABBITMQ_PASSWORD` của môi trường. Nguồn ngoài dùng `tihomo` phải biết giá trị đó; không ai còn biết thì đặt secret thành giá trị mới trước bước 6.

6. Kiểm lại lần cuối, ngay trước khi deploy:

   ```bash
   docker inspect -f '{{.Name}} {{range .NetworkSettings.Networks}}{{.IPAddress}} {{end}}' "$API"
   docker exec "$MQ" rabbitmqctl -q list_connections user peer_host state
   check_zero
   ```

   Chỉ deploy khi mọi `peer_host` là IP của CoreFinance **và** có `ALL ZERO`:

   - Có IP khác: bên gửi đã nối lại, message nó gửi sau đó sẽ mất dù đang thấy `ALL ZERO`. Quay lại bước 2.
   - Không có dòng kết nối nào: CoreFinance mất kết nối. Quay lại bước 2.
   - Không thấy `ALL ZERO`: quay lại bước 3.

   Môi trường cần người duyệt: workflow chờ duyệt nhiều lần. Chạy lại khối lệnh này ngay trước mỗi lần duyệt cho tới khi job hạ tầng bắt đầu; không đạt thì đừng duyệt.

   Deploy ngay sau đó: chạy `deploy-orchestrator.yml` với `full-system` trên đúng nhánh và môi trường, và bật `enable_cloudflared` nếu môi trường có tunnel. Nó deploy hạ tầng, rồi mọi API, rồi frontend. Phải deploy lại tất cả vì deploy hạ tầng xóa mọi container cùng project. Nếu nó dừng giữa chừng, sửa lỗi rồi chạy workflow riêng của phần còn thiếu, theo đúng thứ tự đó.

7. Kiểm broker mới và kết nối của API:

   ```bash
   ids; docker exec "$MQ" rabbitmqctl -q eval 'node().'
   docker inspect -f '{{.Name}} {{range .NetworkSettings.Networks}}{{.IPAddress}} {{end}}' "$API" "$EXCEL"
   docker exec "$MQ" rabbitmqctl -q list_connections user peer_host state
   ```

   - Phải thấy `rabbit@rabbitmq`. Vẫn là 12 ký tự hex thì nhánh vừa deploy chưa có bản sửa.
   - Mỗi IP của CoreFinance và ExcelApi phải có dòng `tihomo … running`; chỉ hai API này nối tới broker. Thiếu thì xem `docker logs` của API đó. `ACCESS_REFUSED` là mật khẩu lệch: chạy lại `deploy-backend-apis.yml` với `services` là `all`, tìm dòng `[OK] RabbitMQ password synced` trong log, rồi chạy lại khối lệnh trên. Log có `[ERROR]` thì xem mục "Đổi mật khẩu RabbitMQ" trong `docs/GITHUB_SECRETS_SETUP.md` ở repo gốc.

8. Bước 4 chỉ có ba dòng thì chỉ cần báo nguồn ngoài gửi lại. Có dòng khác thì tạo lại chúng trước rồi mới báo. Chỉ tạo thứ có trong `~/rabbitmq-extras.txt`; queue của API thì API đã tự tạo ở bước 6.

   Vhost, user và quyền (bỏ dòng đầu nếu vhost là `/`; user không có tag thì bỏ lệnh `set_user_tags`; gõ mật khẩu khi lệnh chờ):

   ```bash
   docker exec "$MQ" rabbitmqctl add_vhost '<vhost>'
   docker exec "$MQ" rabbitmqctl set_permissions -p '<vhost>' tihomo '.*' '.*' '.*'   # cần cho hàm adm dưới đây
   read -rs NEW; printf %s "$NEW" | docker exec -i "$MQ" rabbitmqctl add_user '<user>'; unset NEW
   docker exec "$MQ" rabbitmqctl set_user_tags '<user>' <tag>
   docker exec "$MQ" rabbitmqctl set_permissions -p '<vhost>' '<user>' '<configure>' '<write>' '<read>'
   ```

   Rồi exchange, queue, binding và policy, theo thứ tự đó. Hàm `adm` lấy mật khẩu từ container CoreFinance và không in ra; lệnh chạy được thì không in gì:

   ```bash
   adm() {
     docker exec "$API" printenv RabbitMQ__Password | docker exec -i "$MQ" sh -c '
       IFS= read -r RABBITMQADMIN_PASSWORD; export RABBITMQADMIN_PASSWORD RABBITMQADMIN_USERNAME=tihomo
       rabbitmqadmin "$@"' sh "$@"
   }
   adm --vhost '<vhost>' exchanges declare --name '<tên>' --type <loại> --durable true --auto-delete <auto-delete> --arguments '{}'
   adm --vhost '<vhost>' queues declare --name '<tên>' --type <loại> --durable true --auto-delete <auto-delete> --arguments '{}'
   adm --vhost '<vhost>' bindings declare --source '<exchange nguồn>' --destination-type <loại đích> --destination '<đích>' --routing-key '<routing key>' --arguments '{}'
   docker exec "$MQ" rabbitmqctl set_policy -p '<vhost>' --priority <độ ưu tiên> --apply-to <áp cho> '<tên>' '<mẫu>' '<định nghĩa>'
   ```

   - Tham số phải gõ lại thành JSON: `[{"x-max-length",1000},{"x-queue-type","classic"}]` thành `'{"x-max-length": 1000}'`. Bỏ `x-queue-type` vì đã có `--type`. Giá trị `[]` bên trong là chuỗi rỗng `""`.
   - Binding có nguồn là exchange của API (`CoreFinance…:…`, `ExcelApi…:…`): API chỉ tạo exchange đó khi gửi message đầu tiên, chưa có thì lệnh báo 404. Tạo nó trước, với `--type fanout --durable true --auto-delete false`.
   - Exchange có cột internal là `true`: `rabbitmqadmin` không tạo được, chủ của nó phải tự tạo.

   So với bản đã ghi. Không in gì là đủ; dòng `<` là còn thiếu, dòng `>` là thừa:

   ```bash
   extras | sort | diff ~/rabbitmq-extras.txt -
   ```

   Thừa dòng quyền của `tihomo` ở vhost khác `/` thì gỡ: `docker exec "$MQ" rabbitmqctl clear_permissions -p '<vhost>' tihomo`.

**Quay lại bản chưa có `hostname`:** broker lại khởi động trống, nên làm lại bước 2 tới 8 cho lần deploy đó. Ở bước 7, node khi ấy là `rabbit@` và 12 ký tự hex.

**Chuyển đổi lại sau khi đã quay lại:** vẫn làm từ bước 1, nhưng lần này broker không khởi động trống. Nó mở lại dữ liệu `rabbit@rabbitmq` của lúc quay lại, gồm message, queue, user và mật khẩu khi đó. Mật khẩu `tihomo` được deploy API đặt lại theo secret. Sau bước 7, xem còn gì từ lần trước:

```bash
check_zero
docker exec "$MQ" rabbitmqctl -q list_users
```

- `NOT ZERO`: đó là message cũ. Xử lý như bước 3, đừng xóa khi chưa biết của ai. Message cũ ở `transaction-data` thì CoreFinance tự lấy ra xử lý ngay khi nối lại.
- User không còn dùng: `docker exec "$MQ" rabbitmqctl delete_user '<user>'`. User còn dùng thì giữ mật khẩu của lúc đó, đã đổi sau này thì đổi lại: `read -rs NEW; printf %s "$NEW" | docker exec -i "$MQ" rabbitmqctl change_password '<user>'; unset NEW`.
- Ở bước 8, chạy lệnh `diff` trước và chỉ tạo các dòng `<`.

### Tự kiểm trên development

Làm sau khi development đã chuyển đổi, để chắc chắn broker giữ message.

1. Tạo queue bền có một message lưu bền:

   ```bash
   docker exec "$MQ" sh -c 'export RABBITMQADMIN_USERNAME="$RABBITMQ_DEFAULT_USER" RABBITMQADMIN_PASSWORD="$RABBITMQ_DEFAULT_PASS"
   rabbitmqadmin queues declare --name deploy-check --type classic --durable true --auto-delete false
   rabbitmqadmin publish message --routing-key deploy-check --payload "deploy check" --properties "{\"delivery_mode\": 2}"'
   ```

2. Kiểm. Phải thấy đúng `deploy-check true 1 1` (tên, bền, số message, số message lưu bền):

   ```bash
   ids; docker exec "$MQ" rabbitmqctl -q list_queues name durable messages messages_persistent | grep deploy-check
   ```

3. Chạy `deploy-infrastructure-services.yml`, rồi làm lại bước 2. Lặp lại một lần nữa. Lần nào cũng phải thấy đúng dòng đó. Không thấy thì broker không giữ dữ liệu: đừng bật ghi import.
4. Xóa queue, rồi chạy `deploy-orchestrator.yml` với `full-system` như bước 6 ở trên để có lại API và frontend:

   ```bash
   docker exec "$MQ" rabbitmqctl delete_queue deploy-check
   ```

## Dọn dữ liệu broker cũ

Mỗi lần deploy hạ tầng trước khi chuyển đổi để lại một thư mục dữ liệu cũ trên volume. Broker mới không đọc chúng và deploy không tự xóa. Chỉ dọn khi broker mới đã chạy ổn.

1. Kiểm thư mục đang dùng:

   ```bash
   ids; docker exec "$MQ" rabbitmqctl -q eval 'rabbit:data_dir().'
   ```

   Phải đúng `"/var/lib/rabbitmq/mnesia/rabbit@rabbitmq"`. Khác thì dừng, không xóa gì.

2. Liệt kê dữ liệu cũ và dung lượng:

   ```bash
   OLD=; docker exec "$MQ" rabbitmqctl -q eval 'node().' | grep -qx 'rabbit@rabbitmq' &&
     OLD=$(docker exec "$MQ" find /var/lib/rabbitmq/mnesia -maxdepth 1 -regextype posix-extended -regex '.*/rabbit@[0-9a-f]{12}(-feature_flags|-plugins-expand|\.pid)?')
   [ -n "$OLD" ] && printf '%s\n' "$OLD" | docker exec -i "$MQ" xargs -d '\n' du -sh
   ```

   Mọi dòng phải là `rabbit@` và 12 ký tự hex, có thể thêm đuôi `-feature_flags`, `-plugins-expand` hoặc `.pid`. Không in gì là không có gì để xóa; dừng ở đây.

3. **Không khôi phục được. Dữ liệu cũ có thể chứa sao kê chưa xử lý.** Xóa đúng các mục vừa liệt kê, trong cùng shell:

   ```bash
   [ -n "$OLD" ] && printf '%s\n' "$OLD" | docker exec -i "$MQ" xargs -d '\n' rm -rf --
   ```

4. Chạy lại bước 2. Không in gì là xong.

## Giới hạn cần biết

- **Broker giữ dữ liệu qua các lần deploy hạ tầng** sau khi đã [chuyển đổi](#chuyển-đổi-lần-đầu): queue bền, message lưu bền (gồm hàng lỗi), user và mật khẩu. Riêng mật khẩu `tihomo` được đặt lại theo secret ở mỗi lần deploy API. Message không lưu bền hoặc nằm ở queue tạm vẫn mất khi broker dừng.
- **Deploy hạ tầng xóa mọi container cùng project**, gồm API và frontend. Deploy lại chúng rồi gọi `ids`.
- **Đổi phiên bản broker là chạy bản mới trên dữ liệu đang có.** Xem hướng dẫn nâng cấp của RabbitMQ trước: 3.12 không lên thẳng 4 được, và có thể không lùi lại được.
- **`deploy-frontend-ghcr.yml` chạy `docker volume prune -f`.** Từ Docker Engine 23, lệnh này chỉ xóa volume ẩn danh, không đụng `rabbitmq_data`. Bản cũ hơn có thể xóa `rabbitmq_data` khi broker không có container. Xem phiên bản bằng `docker version --format '{{.Server.Version}}'`; dưới 23 thì chỉ chạy workflow đó khi broker đang chạy.
- **Lô đã ghi vẫn có thể bị báo lỗi.** Xảy ra khi phát kết quả hỏng sau lúc ghi và mọi lần thử sau cũng hỏng. Gửi lại cùng `BatchId` thì nhận kết quả đúng.
- **Một message có thể có nhiều kết quả**, kể cả lỗi rồi thành công, khi nó được giao lại. Kết quả thành công có `batchId` là kết quả đúng.
- **Dòng gửi lại đứng cuối ngày của nó** trong thứ tự giao dịch.
- **Mỗi message thử tối đa 6 lần, khoảng 2 tới 2,5 phút** (lâu hơn nếu database không trả lời). Các message cùng account chờ nhau, nên khi database sập, message cuối của một file lớn có thể chờ rất lâu mới có kết quả. Queue vẫn giữ message.
- **RabbitMQ trước 4.3 đóng channel khi một message chưa được xác nhận quá 30 phút.** Database sập lâu và có từ khoảng 12 message của một account (8 nếu host database không trả lời) là chạm mức này. Log broker có `delivery acknowledgement on channel … timed out`. CoreFinance tự kết nối lại; các message chưa xong được giao lại và thử lại từ đầu, không mất và không ghi trùng. Từ 4.3, queue loại classic như `transaction-data` không còn giới hạn này. Không cần đổi cấu hình.
- **Nhiều message lỗi cùng lúc:** khi database sập, đừng gửi lại cho tới khi `/health` của CoreFinance báo `database` là `Healthy`.

## Dọn queue cũ

`transaction-batch` không còn ai đọc hay gửi. Làm một lần, sau khi bản mới đã chạy. Lệnh đầu từ chối nếu queue còn message hoặc còn consumer; khi đó xem nguyên nhân trước:

```bash
docker exec "$MQ" rabbitmqctl delete_queue transaction-batch --if-empty --if-unused
```

Rồi xóa hai exchange, đúng thứ tự này. Lệnh từ chối nếu exchange còn nối tới nơi khác:

```bash
docker exec "$MQ" rabbitmqctl -q eval '
{ok, Params} = amqp_uri:parse("amqp:///%2F"),
{ok, Connection} = amqp_connection:start(Params),
{ok, Channel} = amqp_connection:open_channel(Connection),
try [amqp_channel:call(Channel, {list_to_atom("exchange.delete"), 0, Name, true, false}) ||
  Name <- [<<"transaction-batch">>, <<"CoreFinance.Contracts.Messages:TransactionBatchInitiated">>]]
after amqp_connection:close(Connection) end.'
```

Không xóa `ExcelApi.Messages:TransactionBatchInitiated`: ExcelApi còn dùng exchange này.
