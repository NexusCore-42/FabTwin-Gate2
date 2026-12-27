"""Exercise a running local Studio server through separate HTTP and HSMS connections."""
import sys
import time
import json
import urllib.request
from urllib.error import HTTPError
import socket
from host_simulator import Host, L, A, U4, item

http, port = map(int, sys.argv[1:])
root = f'http://127.0.0.1:{http}/api/sessions'


def api(path='', data=None):
    request = urllib.request.Request(root+path, None if data is None else json.dumps(data).encode(),
                                     {'Content-Type':'application/json'})
    try:
        with urllib.request.urlopen(request, timeout=10) as r:
            return json.load(r)
    except HTTPError as e:
        raise RuntimeError(e.read()) from e


path = '/'+api('', {'scenarioId':'protocol'})['id']
print('Session', path, flush=True)


def cmd(action, **args):
    live = api(path)
    return api(path+'/'+action, dict(runId=live['id'], expectedVersion=live['revision'],
                                    commandId=str(time.time_ns()), payload=dict(equipmentId='etch-a', **args)))


def monitor():
    return api(path+'/protocol')


def wait(predicate):
    for _ in range(150):
        if predicate():
            return
        time.sleep(.06)
    raise AssertionError('Timeout '+str(monitor()['messages'][-1:]))


def call(action):
    return api(path+'/protocol/'+action, {'port':port})


def query(*ids):
    return host.ask(1, 3, L(*(U4(i) for i in ids)))


def ceids():
    return [row[2][1] for row in list(host.events.queue) if row[0]==6]


def alarm(code):
    return any(s==5 and body[:2]==[bytes([code]),3001] for s, _, body in list(host.events.queue))


call('start')
try:
    try:
        api('/'+api('', {'scenarioId':'protocol'})['id']+'/protocol/start',{'port':port})
        raise AssertionError('Port conflict allowed')
    except RuntimeError as e:
        assert 'Port unavailable' in str(e)
    with socket.create_connection(('127.0.0.1',port),timeout=15) as idle:
        wait(lambda:monitor()['connection']=='Connected')
        assert idle.recv(1)==b''
    wait(lambda:any(m['body']=='T7' for m in monitor()['messages']))
    print('PASS T7 before select')
    lost=Host(port,ack=False)
    lost.establish()
    wait(lambda:monitor()['pending']==1)
    tx=next(m for m in reversed(monitor()['messages']) if m['name']=='S6F11')
    lost.sock.shutdown(socket.SHUT_RDWR)
    lost.sock.close()
    wait(lambda:monitor()['connection']=='Listening' and monitor()['pending']==0)
    host=Host(port)
    host.establish()
    host.send(6,12,item(32,bytes(1)),0,tx['systemBytes'])
    wait(lambda:any(m['outcome']=='Unmatched' and m['systemBytes']==tx['systemBytes'] for m in monitor()['messages']))
    print('PASS old ACK rejected after unexpected disconnect')
    assert host.ask(1,1)==['FABTWIN','5A']
    assert query(1001,1003,9999)==['etch-a','OnlineRemote',[]]
    assert host.ask(7,19)==['ETCH-R1@1','ETCH-R1@2']
    recipe=json.loads(host.ask(7,5,A('ETCH-R1@2'))[1])
    assert recipe['body']['durationUs']==35
    assert host.ask(7,5,A('missing'))==[]
    assert host.remote('START')[0]==bytes([1])
    assert host.remote('PAUSE',L(L(A('EQID'),U4(2))))[0]==bytes([3])
    cmd('equipment-local')
    assert query(1003)==['OnlineLocal']
    assert host.remote('PAUSE')[0]==bytes([2])
    cmd('equipment-remote')
    cmd('start')
    wait(lambda:2301 in ceids())
    assert query(1004,1006,1009)==['Processing','2','wafer-a']
    assert host.ask(1,15)==bytes(1)
    assert host.remote('PAUSE')[0]==bytes([2])
    assert host.ask(1,17)==bytes(1)
    assert host.remote('PAUSE',ident=500)[0]==bytes(1)
    commit=api(path)['commitSequence']
    assert host.remote('PAUSE',ident=500)[0]==bytes(1)
    assert api(path)['commitSequence']==commit
    assert host.remote('PAUSE')[0]==bytes([2])
    assert query(1004)==['Paused']
    start=int(query(1013)[0])
    cmd('step')
    now=int(query(1013)[0])
    assert now>start and query(1004)==['Paused']
    assert host.remote('RESUME')[0]==bytes(1)
    work=api(path)['state']['equipment/etch-a']['chambers'][0]['work']
    assert work['due']['microseconds']==now+35
    cmd('equipment-fault',reason='Gate5A')
    wait(lambda:alarm(133))
    assert query(1004,1012)==['Fault','1']
    assert host.remote('RESUME')[0]==bytes([2])
    fault=api(path)['state']['equipment/etch-a']['faultHistory'][-1]
    assert not fault.get('acknowledgedBy')
    for action in ['ack-fault','clear-fault']:
        fault=api(path)['state']['equipment/etch-a']['faultHistory'][-1]
        cmd(action,faultId=fault['id'],version=fault['version'],operator='qa',confirmed=True,reason='Verified')
    wait(lambda:alarm(5))
    assert query(1004,1012)==['Processing','0']
    cmd('withdraw-recipe',recipeId='ETCH-R1',revision=2,digest=recipe['digest'],operator='qa',confirmed=True,reason='Exclude new use')
    assert host.ask(7,19)==['ETCH-R1@1']
    assert query(1006)==['2']
    before=api(path)
    first_events=list(host.events.queue)
    host.close()
    wait(lambda:monitor()['connection']=='Listening')
    host=Host(port,ack=False)
    host.establish()
    assert query(1004,1009)==['Processing','wafer-a']
    assert api(path)['state']==before['state']
    wait(lambda:any(row['outcome']=='Timeout' for row in monitor()['messages']))
    late=next(m for m in reversed(monitor()['messages']) if m['outcome']=='Timeout')
    host.send(6,12,item(32,bytes(1)),0,late['systemBytes'])
    wait(lambda:any(m['outcome']=='Unmatched' and m['systemBytes']==late['systemBytes'] for m in monitor()['messages']))
    print('PASS T3 late response')
    host.ack=True
    cmd('resume')
    wait(lambda:2302 in ceids() and 2301 in ceids())
    cmd('resume')
    wait(lambda:api(path)['status']=='Completed')
    wait(lambda:ceids().count(2302)==2)
    assert query(1011)==['2']
    after=api(path)
    jobs=after['state']['device-jobs/etch-a']['processJobs']
    events=[body for stream, _, body in first_events+list(host.events.queue) if stream==6]
    created=[body[2][0][1] for body in events if body[1]==2201]
    assert len(created)==1 and created[0][1]=='ProcessJobCreated/'+jobs[0]['id'], created
    assert created[0][8]==''
    transfers=[body[2][0][1] for body in events if body[1]==2303]
    wafers=[w['value'] for w in jobs[0]['processed']]
    assert [(r[1],r[5]) for r in transfers]==[
        ('RobotWaferTransferCompleted/'+w,location) for w in wafers for location in (w,'')
    ], transfers
    assert all(len(r)==10 for r in created+transfers)
    print('PASS G5A-01', created[0][1], [(r[1],r[5]) for r in transfers])
    assert len(jobs)==1 and len(set(w['value'] for w in jobs[0]['processed']))==len(jobs[0]['processingRuns'])==2
    wait(lambda:monitor()['pending']==0)
    n=len(monitor()['messages'])
    history=api(path+'/history/'+str(after['commitSequence']))
    assert history['state']==after['state'] and len(monitor()['messages'])==n
    print('PASS',history['stateHash'],ceids())
    host.close()
finally:
    call('stop')
