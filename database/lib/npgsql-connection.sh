#!/usr/bin/env bash
# parse_npgsql: turn an Npgsql connection string into PG_HOST, PG_PORT, PG_DB, PG_USER, PG_PASS.
# Fail-closed. Never prints a value: errors name the segment number, plus the key only when it is
# a known Npgsql keyword (an unknown "key" may be a fragment of a password containing ';').
# Source this file; it defines functions only.

# Npgsql 10.0.3 NpgsqlConnectionStringBuilder keywords and synonyms (extracted by reflection).
NPGSQL_KNOWN_KEYWORDS=(
  'Application Name'
  'Array Nullability Mode'
  'Auto Prepare Min Usages'
  'Cancellation Timeout'
  'Channel Binding'
  'Check Certificate Revocation'
  'Client Encoding'
  'Command Timeout'
  'Connection Idle Lifetime'
  'Connection Lifetime'
  'Connection Pruning Interval'
  'Database'
  'DB'
  'Encoding'
  'Enlist'
  'GSS Encryption Mode'
  'Host'
  'Host Recheck Seconds'
  'Include Error Detail'
  'Include Failed Batched Command'
  'Include Realm'
  'Internal Command Timeout'
  'Keepalive'
  'Kerberos Service Name'
  'Krbsrvname'
  'Load Balance Hosts'
  'Load Balance Timeout'
  'Load Table Composites'
  'Log Parameters'
  'Max Auto Prepare'
  'Maximum Pool Size'
  'Minimum Pool Size'
  'Multiplexing'
  'No Reset On Close'
  'Options'
  'Passfile'
  'Password'
  'Persist Security Info'
  'Pooling'
  'Port'
  'PSW'
  'PWD'
  'Read Buffer Size'
  'Require Auth'
  'Root Certificate'
  'Search Path'
  'Server'
  'Server Compatibility Mode'
  'Socket Receive Buffer Size'
  'Socket Send Buffer Size'
  'SSL Certificate'
  'SSL Key'
  'SSL Mode'
  'SSL Negotiation'
  'SSL Password'
  'Target Session Attributes'
  'TCP Keepalive'
  'TCP Keepalive Interval'
  'TCP Keepalive Time'
  'Timeout'
  'Timezone'
  'Trust Server Certificate'
  'UID'
  'User Id'
  'User Name'
  'UserId'
  'Username'
  'Write Buffer Size'
  'Write Coalescing Buffer Threshold Bytes'
)

_npgsql_known_keyword() {  # prints the canonical keyword for a lowercased key, or fails
  local key=$1 kw
  for kw in "${NPGSQL_KNOWN_KEYWORDS[@]}"; do
    if [[ ${kw,,} == "$key" ]]; then printf '%s' "$kw"; return 0; fi
  done
  return 1
}

_npgsql_trim() {  # usage: _npgsql_trim <value>; prints value without leading/trailing whitespace
  local v=$1
  v="${v#"${v%%[![:space:]]*}"}"
  v="${v%"${v##*[![:space:]]}"}"
  printf '%s' "$v"
}

parse_npgsql() {  # usage: parse_npgsql "$CONN"
  local s=$1 c seg='' q=0 i k v n=0 kw
  local -a segs=()
  PG_HOST='' PG_PORT=5432 PG_DB='' PG_USER='' PG_PASS=''

  for ((i = 0; i < ${#s}; i++)); do
    c=${s:i:1}
    if [[ $c == '"' ]]; then
      q=$((1 - q)); seg+=$c
    elif [[ $c == ';' && $q == 0 ]]; then
      segs+=("$seg"); seg=''
    else
      seg+=$c
    fi
  done
  segs+=("$seg")
  if ((q != 0)); then echo "connection string: unbalanced quote" >&2; return 1; fi

  for seg in "${segs[@]}"; do
    [[ $seg =~ ^[[:space:]]*$ ]] && continue
    n=$((n + 1))
    if [[ $seg != *=* ]]; then echo "connection string: malformed segment #$n" >&2; return 1; fi
    if [[ $seg == *[[:cntrl:]]* ]]; then
      echo "connection string: control character in segment #$n" >&2; return 1
    fi
    k=$(_npgsql_trim "${seg%%=*}"); k=${k,,}
    v=$(_npgsql_trim "${seg#*=}")
    if [[ ${#v} -ge 2 && $v == '"'*'"' ]]; then
      v=${v:1:${#v}-2}; v=${v//'""'/'"'}
    fi
    case $k in
      host | server) PG_HOST=$v ;;
      port) PG_PORT=$v ;;
      database | db) PG_DB=$v ;;
      username | 'user name' | userid | 'user id' | uid) PG_USER=$v ;;
      password | psw | pwd) PG_PASS=$v ;;
      *)
        if kw=$(_npgsql_known_keyword "$k"); then
          echo "connection string: unsupported key '$kw' in segment #$n" >&2
        else
          echo "connection string: unsupported key in segment #$n" >&2
        fi
        return 1
        ;;
    esac
  done

  if [[ ! $PG_HOST =~ ^[A-Za-z0-9._-]+$ ]]; then echo "connection string: invalid or missing Host" >&2; return 1; fi
  if [[ ! $PG_PORT =~ ^[0-9]{1,5}$ ]] || ((10#$PG_PORT < 1 || 10#$PG_PORT > 65535)); then
    echo "connection string: invalid Port" >&2; return 1
  fi
  PG_PORT=$((10#$PG_PORT))
  if [[ ! $PG_DB =~ ^[A-Za-z0-9._-]+$ ]]; then echo "connection string: invalid or missing Database" >&2; return 1; fi
  if [[ -z $PG_USER ]]; then echo "connection string: missing Username" >&2; return 1; fi
  if [[ -z $PG_PASS ]]; then echo "connection string: missing Password" >&2; return 1; fi
  return 0
}
